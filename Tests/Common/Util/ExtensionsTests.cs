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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using Moq.Protected;
using Newtonsoft.Json;
using NodaTime;
using NUnit.Framework;
using Python.Runtime;
using QuantConnect.Algorithm;
using QuantConnect.Algorithm.CSharp;
using QuantConnect.Algorithm.Framework.Alphas;
using QuantConnect.Data;
using QuantConnect.Data.Auxiliary;
using QuantConnect.Data.Fundamental;
using QuantConnect.Data.Market;
using QuantConnect.Data.UniverseSelection;
using QuantConnect.Indicators;
using QuantConnect.Interfaces;
using QuantConnect.Lean.Engine.DataFeeds;
using QuantConnect.Lean.Engine.HistoricalData;
using QuantConnect.Orders;
using QuantConnect.Orders.Fees;
using QuantConnect.Packets;
using QuantConnect.Python;
using QuantConnect.Scheduling;
using QuantConnect.Securities;
using QuantConnect.Tests.Brokerages;
using QuantConnect.Tests.Engine.DataFeeds;
using QuantConnect.Util;

namespace QuantConnect.Tests.Common.Util
{
    [TestFixture]
    public class ExtensionsTests
    {
        [TestCase("00000001", TradeConditionFlags.Regular)]
        [TestCase("20000021", TradeConditionFlags.Regular, TradeConditionFlags.IntermarketSweep, TradeConditionFlags.TradeThroughExempt)]
        public void GetEnumValuesInValue(string saleCondition, params TradeConditionFlags[] expected)
        {
            var parsed = uint.Parse(saleCondition, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var enums = Extensions.GetFlags<TradeConditionFlags>(parsed).ToArray();
            Assert.AreEqual(expected, enums);
        }

        // GOOGL traded as GOOG until 2014-04-02 and as GOOGL from 2014-04-03, New York time
        [TestCase("Pacific/Honolulu", "2014-04-03 08:00", false, false, "GOOGL", "GOOGL")]
        [TestCase("Asia/Tokyo", "2014-04-02 16:00", false, false, "GOOG", "GOOG")]
        [TestCase("America/New_York", "2014-04-03 14:00", false, false, "GOOG", "GOOGL")]
        [TestCase("America/New_York", "2014-04-02 18:00", false, false, "GOOG", "GOOG")]
        [TestCase("America/New_York", "2014-04-03 14:00", true, true, "GOOGL", "GOOGL")]
        [TestCase("America/New_York", "2014-04-03 14:00", true, true, "GOOG", "GOOGL")]
        public void GetOrAddUnrequestedSecurityMapsOptionsOnTheUnderlyingExchangesCurrentDate(string timeZone, string utcNow, bool liveMode,
            bool warmingUp, string underlyingTicker, string expectedUnderlyingTicker)
        {
            // the map file provider is looked up in the composer, which another test can reset
            if (Composer.Instance.GetPart<IMapFileProvider>() == null)
            {
                Composer.Instance.AddPart(TestGlobals.MapFileProvider);
            }
            SymbolCache.Clear();
            try
            {
                var googl = Symbol.Create("GOOGL", SecurityType.Equity, Market.USA);
                var currentGoog = Symbol.Create("GOOG", SecurityType.Equity, Market.USA);
                var option = Symbol.CreateOption(new Symbol(googl.ID, underlyingTicker), Market.USA, OptionStyle.American, OptionRight.Call,
                    100m, new DateTime(2050, 1, 21));

                var algorithm = new AlgorithmStub();
                algorithm.SetTimeZone(timeZone);
                algorithm.SetLiveMode(liveMode);
                algorithm.SetDateTime(Parse.DateTime(utcNow));
                if (warmingUp)
                {
                    algorithm.SetWarmUp(TimeSpan.FromDays(1));
                    algorithm.PostInitialize();
                    Assert.IsTrue(algorithm.IsWarmingUp);
                }
                if (expectedUnderlyingTicker == "GOOGL")
                {
                    Assert.AreEqual(currentGoog.ID, algorithm.AddEquity("GOOG").Symbol.ID);
                }

                Assert.IsTrue(algorithm.GetOrAddUnrequestedSecurity(option, out var security));

                Assert.AreEqual(option.ID, security.Symbol.ID);
                Assert.AreEqual(googl.ID, security.Symbol.Underlying.ID);
                Assert.AreEqual(expectedUnderlyingTicker, security.Symbol.Underlying.Value);
                Assert.AreEqual(googl.ID, SymbolCache.GetSymbol(expectedUnderlyingTicker).ID);
                if (expectedUnderlyingTicker == "GOOGL")
                {
                    // the old ticker still resolves to the security trading under it today
                    Assert.AreEqual(currentGoog.ID, SymbolCache.GetSymbol("GOOG").ID);
                    Assert.AreEqual(currentGoog.ID, algorithm.AddEquity("GOOG").Symbol.ID);
                }
            }
            finally
            {
                SymbolCache.Clear();
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(6)]
        public void GetConsumingEnumerableOrNullReturnsEveryItem(int count)
        {
            using var collection = new BlockingCollection<int>();
            var expected = Enumerable.Range(0, count).ToList();
            expected.ForEach(collection.Add);
            collection.CompleteAdding();

            var items = collection.GetConsumingEnumerableOrNull();

            Assert.IsNotNull(items);
            CollectionAssert.AreEqual(expected, items.ToList());
        }

        [Test]
        public void GetConsumingEnumerableOrNullReturnsNullWhenCompletedWithoutItems()
        {
            using var collection = new BlockingCollection<int>();
            collection.CompleteAdding();

            Assert.IsNull(collection.GetConsumingEnumerableOrNull());
        }

        [Test]
        public void GetConsumingEnumerableOrNullWaitsForTheProducer()
        {
            using var collection = new BlockingCollection<int>();
            var producer = Task.Run(() =>
            {
                Thread.Sleep(100);
                collection.Add(1);
                Thread.Sleep(100);
                collection.Add(2);
                collection.Add(3);
                collection.CompleteAdding();
            });

            var items = collection.GetConsumingEnumerableOrNull();

            Assert.IsNotNull(items);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, items.ToList());
            Assert.IsTrue(producer.Wait(TimeSpan.FromSeconds(5)));
        }

        [Test]
        public void GetConsumingEnumerableOrNullWaitsForTheProducerToCompleteWithoutItems()
        {
            using var collection = new BlockingCollection<int>();
            var producer = Task.Run(() =>
            {
                Thread.Sleep(100);
                collection.CompleteAdding();
            });

            Assert.IsNull(collection.GetConsumingEnumerableOrNull());
            Assert.IsTrue(producer.Wait(TimeSpan.FromSeconds(5)));
        }

        [TestCase(Market.CME, DataMappingMode.OpenInterest, DataMappingMode.OpenInterest)]
        [TestCase(Market.CME, DataMappingMode.OpenInterestAnnual, DataMappingMode.OpenInterestAnnual)]
        [TestCase(Market.EUREX, DataMappingMode.OpenInterest, DataMappingMode.LastTradingDay)]
        [TestCase(Market.HKFE, DataMappingMode.OpenInterest, DataMappingMode.LastTradingDay)]
        [TestCase(Market.ICE, DataMappingMode.OpenInterest, DataMappingMode.LastTradingDay)]
        [TestCase(Market.KRX, DataMappingMode.OpenInterest, DataMappingMode.LastTradingDay)]
        [TestCase(Market.KRX, DataMappingMode.OpenInterestAnnual, DataMappingMode.LastTradingDay)]
        [TestCase(Market.KRX, DataMappingMode.FirstDayMonth, DataMappingMode.FirstDayMonth)]
        public void GetUniverseMappingModeOrDefault(string market, DataMappingMode settingsMode, DataMappingMode expected)
        {
            var settings = new UniverseSettings(Resolution.Daily, 1, true, false, TimeSpan.Zero) { DataMappingMode = settingsMode };

            Assert.AreEqual(expected, settings.GetUniverseMappingModeOrDefault(SecurityType.Future, market));
        }

        [TestCase("tt", "", "tt")]
        [TestCase("tt", "t", "t")]
        [TestCase("tt", "tt", "")]
        [TestCase("tt", "asda", "tt")]
        [TestCase("tt", "1", "tt")]
        public void RemoveFromEnd(string input, string removal, string expected)
        {
            Assert.AreEqual(expected, input.RemoveFromEnd(removal));
        }

        [TestCase("A test", 1)]
        [TestCase("[\"A test\"]", 1)]
        [TestCase("[\"A test\", \"something else\"]", 2)]
        public void DeserializeList(string input, int count)
        {
            var result = input.DeserializeList();
            Assert.AreEqual(count, result.Count);
            Assert.AreEqual("A test", result[0]);
            if (count == 2)
            {
                Assert.AreEqual("something else", result[1]);
            }
        }

        private class DeserializeListObject { public int Property { get; set; } }
        [TestCase("{ \"property\": 10}", 1)]
        [TestCase("[{ \"property\": 10}]", 1)]
        [TestCase("[{ \"property\": 10}, { \"property\": 20 }]", 2)]
        public void DeserializeObjectList(string input, int count)
        {
            var result = input.DeserializeList<DeserializeListObject>();
            Assert.AreEqual(count, result.Count);
            Assert.AreEqual(10, result[0].Property);
            if (count == 2)
            {
                Assert.AreEqual(20, result[1].Property);
            }
        }

        [Test]
        public void EditorBrowsableNeverExtensionMethodsAreNotBoundToPythonInstances()
        {
            var order = new MarketOrder(Symbols.SPY, 100, DateTime.UtcNow);
            var config = new SubscriptionDataConfig(typeof(TradeBar), Symbols.SPY, Resolution.Minute, TimeZones.NewYork,
                TimeZones.NewYork, true, true, false);

            using (Py.GIL())
            {
                var module = PyModule.FromString("testModule",
                    @"
from AlgorithmImports import *

def check(symbol: Symbol, order: Order, config: SubscriptionDataConfig):
    hidden = (hasattr(symbol, 'requires_mapping'), hasattr(order, 'try_get_contingent_orders'), hasattr(config, 'ticker_should_be_mapped'))
    visible = (hasattr(order, 'is_contingent'), order.is_contingent(), OrderStatus.FILLED.is_open())
    static_forms = (Extensions.requires_mapping(symbol), SubscriptionDataConfigExtensions.ticker_should_be_mapped(config))
    return hidden, visible, static_forms
");

                dynamic check = module.GetAttr("check");
                var result = check(Symbols.SPY, order, config);

                // hidden extensions are not bound to the instance
                Assert.IsFalse((bool)result[0][0]);
                Assert.IsFalse((bool)result[0][1]);
                Assert.IsFalse((bool)result[0][2]);
                // the other extensions are
                Assert.IsTrue((bool)result[1][0]);
                Assert.IsFalse((bool)result[1][1]);
                Assert.IsFalse((bool)result[1][2]);
                // the static forms still work
                Assert.AreEqual(Symbols.SPY.RequiresMapping(), (bool)result[2][0]);
                Assert.AreEqual(config.TickerShouldBeMapped(), (bool)result[2][1]);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ConvertPythonSymbolEnumerableSingle(bool useSymbol)
        {
            using (Py.GIL())
            {
                PyObject source = null;
                if (useSymbol)
                {
                    source = Symbols.SPY.ToPython();
                }
                else
                {
                    SymbolCache.Set("SPY", Symbols.SPY);
                    source = "SPY".ToPython();
                }
                var enumerable = source.ConvertToSymbolEnumerable();
                for (var i = 0; i < 2; i++)
                {
                    var symbols = enumerable.ToList();
                    Assert.AreEqual(1, symbols.Count);
                    Assert.AreEqual(Symbols.SPY, symbols[0]);
                }
                source.Dispose();
            }
        }

        [TestCase("pylist")]
        [TestCase("pyiterable")]
        [TestCase("csharp")]
        public void ConvertPythonSymbolEnumerablePyList(string testCase)
        {
            using (Py.GIL())
            {
                PyObject source = null;
                if (testCase == "csharp")
                {
                    source = (new[] { Symbols.SPY, Symbols.AAPL }).ToPython();
                }
                else if (testCase == "pylist")
                {
                    source = new PyList((new[] { Symbols.SPY.ToPython(), Symbols.AAPL.ToPython() }));
                }
                else
                {
                    source = new PyIterable((new[] { Symbols.SPY, Symbols.AAPL }).ToPython());
                }
                var enumerable = source.ConvertToSymbolEnumerable();
                for (var i = 0; i < 2; i++)
                {
                    var symbols = enumerable.ToList();
                    Assert.AreEqual(2, symbols.Count);
                    Assert.AreEqual(Symbols.SPY, symbols[0]);
                    Assert.AreEqual(Symbols.AAPL, symbols[1]);
                }
                source.Dispose();
            }
        }

        [Test]
        public void ConvertPythonSymbolEnumerableCSharp()
        {
            using (Py.GIL())
            {
                using var source = (new[] { Symbols.SPY, Symbols.AAPL }).ToPython();
                var enumerable = source.ConvertToSymbolEnumerable();
                for (var i = 0; i < 2; i++)
                {
                    var symbols = enumerable.ToList();
                    Assert.AreEqual(2, symbols.Count);
                    Assert.AreEqual(Symbols.SPY, symbols[0]);
                    Assert.AreEqual(Symbols.AAPL, symbols[1]);
                }
            }
        }

        [Test]
        public void NonExistingEmptyDirectory()
        {
            var nonexistingDirectory = $"NonExistingEmptyDirectory-{new Guid()}";
            Assert.IsTrue(nonexistingDirectory.IsDirectoryEmpty());
        }

        [Test]
        public void EmptyDirectory()
        {
            var directory = $"EmptyDirectory-{new Guid()}";
            Directory.CreateDirectory(directory);
            Assert.IsTrue(directory.IsDirectoryEmpty());

            Directory.Delete(directory, true);
        }

        [Test]
        public void DirectoryWithFile()
        {
            var directory = $"DirectoryWithFile-{new Guid()}";
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "test"), "test");

            Assert.IsFalse(directory.IsDirectoryEmpty());

            Directory.Delete(directory, true);
        }

        [Test]
        public void DirectoryWithDirectory()
        {
            var directory = $"DirectoryWithDirectory-{new Guid()}";
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(Path.Combine(directory, "test"));

            Assert.IsFalse(directory.IsDirectoryEmpty());

            Directory.Delete(directory, true);
        }

        [Test]
        public void EmptyDirectoryCached()
        {
            var directory = $"EmptyDirectoryCached-{new Guid()}";
            Directory.CreateDirectory(directory);

            Assert.IsTrue(directory.IsDirectoryEmpty());

            File.WriteAllText(Path.Combine(directory, "test"), "test");

            Assert.IsTrue(directory.IsDirectoryEmpty());

            Directory.Delete(directory, true);
        }

        [Test]
        public void ToMD5()
        {
            var result = "pinochopinochopino   ".ToMD5();
            Assert.AreEqual("261db8a511d4c433fe58f8b9870fc88e", result);
        }

        [Test]
        public void ToSha256()
        {
            var result = "pinochopinochopino   ".ToSHA256();
            Assert.AreEqual("327a5a3b33aef00daf26e414542e12bf4205adb716475fa22e53a178e5d8baca", result);
        }

        [TestCase("1000", 0)]
        [TestCase("0", 0)]
        [TestCase("1", 0)]
        [TestCase("1.0", 1)]
        [TestCase("0.01", 2)]
        [TestCase("0.001", 3)]
        [TestCase("0.0001", 4)]
        [TestCase("0.00001", 5)]
        [TestCase("0.000001", 6)]
        public void GetDecimalPlaces(string decimalInput, int expectedResult)
        {
            var value = decimal.Parse(decimalInput, NumberStyles.Any, CultureInfo.InvariantCulture);
            Assert.AreEqual(expectedResult, value.GetDecimalPlaces());
        }

        [TestCase(0, 10, 110)]
        [TestCase(900, 10, 110)]
        [TestCase(500, 10, 10)]

        [TestCase(0, 100, 100)]
        [TestCase(100, 100, 100)]
        [TestCase(500, 100, 100)]
        [TestCase(990, 100, 200)]
        [TestCase(900, 100, 200)]

        [TestCase(0, 1000, 1500)]
        [TestCase(100, 1000, 1000)]
        [TestCase(500, 1000, 1000)]
        [TestCase(990, 1000, 1500)]

        [TestCase(0, 10000, 10500)]
        [TestCase(100, 10000, 10000)]
        [TestCase(500, 10000, 10000)]
        [TestCase(990, 10000, 10500)]
        public void UnevenSecondWaitTime(int nowMilliseconds, int waitInterval, int expectedWaitInterval)
        {
            var nowUtc = new DateTime(2022, 04, 1);
            nowUtc = nowUtc.AddMilliseconds(nowMilliseconds);

            Assert.AreEqual(expectedWaitInterval, nowUtc.GetSecondUnevenWait(waitInterval));
        }

        [TestCase(SecurityType.Cfd, "20501231", false)]
        [TestCase(SecurityType.Equity, "20501231", false)]
        [TestCase(SecurityType.Base, "20501231", false)]
        [TestCase(SecurityType.Forex, "20501231", false)]
        [TestCase(SecurityType.Crypto, "20501231", false)]
        [TestCase(SecurityType.Index, "20501231", false)]

        [TestCase(SecurityType.Option, null, false)]
        [TestCase(SecurityType.Future, null, false)]
        [TestCase(SecurityType.FutureOption, null, false)]
        [TestCase(SecurityType.IndexOption, null, false)]

        [TestCase(SecurityType.Option, "20501231", true)]
        [TestCase(SecurityType.Future, "20501231", true)]
        [TestCase(SecurityType.FutureOption, "20501231", true)]
        [TestCase(SecurityType.IndexOption, "20501231", true)]
        public void GetDelistingDate(SecurityType securityType, string expectedExpiration, bool isChain)
        {
            Symbol symbol = null;

            switch (securityType)
            {
                case SecurityType.Base:
                    symbol = Symbol.CreateBase(typeof(IndexedBaseData), Symbols.AAPL, Market.USA);
                    break;
                case SecurityType.Equity:
                    symbol = Symbols.AAPL;
                    break;
                case SecurityType.Option:
                    symbol = Symbols.SPY_C_192_Feb19_2016;
                    if (isChain)
                    {
                        symbol = symbol.Canonical;
                    }
                    else
                    {
                        expectedExpiration = symbol.ID.Date.ToString(DateFormat.EightCharacter, CultureInfo.InvariantCulture);
                    }
                    break;
                case SecurityType.Forex:
                    symbol = Symbols.EURUSD;
                    break;
                case SecurityType.Future:
                    symbol = Symbols.Fut_SPY_Feb19_2016;
                    if (isChain)
                    {
                        symbol = symbol.Canonical;
                    }
                    else
                    {
                        expectedExpiration = symbol.ID.Date.ToString(DateFormat.EightCharacter, CultureInfo.InvariantCulture);
                    }
                    break;
                case SecurityType.Cfd:
                    symbol = Symbols.DE30EUR;
                    break;
                case SecurityType.Crypto:
                    symbol = Symbols.BTCEUR;
                    break;
                case SecurityType.FutureOption:
                    symbol = Symbols.CreateFutureOptionSymbol(Symbols.Fut_SPY_Feb19_2016, OptionRight.Call, 10, new DateTime(2022, 05, 01));
                    if (isChain)
                    {
                        symbol = symbol.Canonical;
                    }
                    else
                    {
                        expectedExpiration = symbol.ID.Date.ToString(DateFormat.EightCharacter, CultureInfo.InvariantCulture);
                    }
                    break;
                case SecurityType.Index:
                    symbol = Symbols.SPX;
                    break;
                case SecurityType.IndexOption:
                    symbol = Symbol.CreateOption(Symbols.SPX, Symbols.SPX.ID.Market, OptionStyle.European, OptionRight.Call, 1, new DateTime(2022, 05, 02));
                    if (isChain)
                    {
                        symbol = symbol.Canonical;
                    }
                    else
                    {
                        expectedExpiration = symbol.ID.Date.ToString(DateFormat.EightCharacter, CultureInfo.InvariantCulture);
                    }
                    break;
                default:
                    break;
            }
            var mapFile = TestGlobals.MapFileProvider.Get(AuxiliaryDataKey.Create(symbol)).ResolveMapFile(symbol);
            Assert.AreEqual(Time.ParseDate(expectedExpiration), symbol.GetDelistingDate(mapFile));
        }

        [TestCase("20220101", false, true, Resolution.Daily)]
        [TestCase("20220101", false, false, Resolution.Daily)]
        [TestCase("20220103 09:31", true, false, Resolution.Minute)]
        [TestCase("20220103 07:31", false, false, Resolution.Minute)]
        [TestCase("20220103 07:31", false, false, Resolution.Daily)]
        [TestCase("20220103 07:31", true, true, Resolution.Daily)]
        [TestCase("20220103 08:31", true, true, Resolution.Daily)]
        public void IsMarketOpenSecurity(string exchangeTime, bool expectedResult, bool extendedMarketHours, Resolution resolution)
        {
            var security = CreateSecurity(Symbols.SPY);
            var utcTime = Time.ParseDate(exchangeTime).ConvertToUtc(security.Exchange.TimeZone);
            security.SetLocalTimeKeeper(new LocalTimeKeeper(utcTime, security.Exchange.TimeZone));

            Assert.AreEqual(expectedResult, security.IsMarketOpen(extendedMarketHours));
        }

        [TestCase("20220101", false, true)]
        [TestCase("20220101", false, false)]
        [TestCase("20220103 09:31", true, false)]
        [TestCase("20220103 07:31", false, false)]
        [TestCase("20220103 08:31", true, true)]
        public void IsMarketOpenSymbol(string nyTime, bool expectedResult, bool extendedMarketHours)
        {
            var utcTime = Time.ParseDate(nyTime).ConvertToUtc(TimeZones.NewYork);
            Assert.AreEqual(expectedResult, Symbols.SPY.IsMarketOpen(utcTime, extendedMarketHours));
        }

        [TestCase("CL XTN6UA1G9QKH")]
        [TestCase("ES VU1EHIDJYLMP")]
        [TestCase("ES VRJST036ZY0X")]
        [TestCase("GE YYBCLAZG1NGH")]
        [TestCase("GE YTC58AEQ4C8X")]
        [TestCase("BTC XTU2YXLMT1XD")]
        [TestCase("UB XUIP59QUPVS5")]
        [TestCase("NQ XUERCWA6EWAP")]
        [TestCase("PL XVJ4OQA3JSN5")]
        public void AdjustSymbolByOffsetTest(string future)
        {
            var sid = SecurityIdentifier.Parse(future);
            var symbol = new Symbol(sid, sid.Symbol);

            Assert.AreEqual(symbol.ID.Date, symbol.AdjustSymbolByOffset(0).ID.Date);

            var nextExpiration = symbol.AdjustSymbolByOffset(1);
            Assert.Greater(nextExpiration.ID.Date, symbol.ID.Date);

            var nextNextExpiration = symbol.AdjustSymbolByOffset(2);
            Assert.Greater(nextNextExpiration.ID.Date, nextExpiration.ID.Date);
        }

        [TestCase("MDTUSD XJ")]
        [TestCase("BTCEUR XJ")]
        [TestCase("BTCUSDC XJ")]
        [TestCase("BTCUSDT XJ")]
        public void GDAXMarketNameCompatibilityWithCoinbase(string gdaxTicker)
        {
            var sid = SecurityIdentifier.Parse(gdaxTicker);

            Assert.AreEqual(Market.Coinbase, sid.Market);
        }

        [TestCase("A", "a")]
        [TestCase("", "")]
        [TestCase(null, null)]
        [TestCase("Buy", "buy")]
        [TestCase("BuyTheDip", "buyTheDip")]
        public void ToCamelCase(string toConvert, string expected)
        {
            Assert.AreEqual(expected, toConvert.ToCamelCase());
        }

        [Test]
        public void BatchAlphaResultPacket()
        {
            var btcusd = Symbol.Create("BTCUSD", SecurityType.Crypto, Market.Coinbase);
            var insights = new List<Insight>
            {
                new Insight(DateTime.UtcNow, btcusd, Time.OneMillisecond, InsightType.Price, InsightDirection.Up, 1, 2, "sourceModel1"),
                new Insight(DateTime.UtcNow, btcusd, Time.OneSecond, InsightType.Price, InsightDirection.Down, 1, 2, "sourceModel1")
            };
            var orderEvents = new List<OrderEvent>
            {
                new OrderEvent(1, btcusd, DateTime.UtcNow, OrderStatus.Submitted, OrderDirection.Buy, 0, 0, OrderFee.Zero, message: "OrderEvent1"),
                new OrderEvent(1, btcusd, DateTime.UtcNow, OrderStatus.Filled, OrderDirection.Buy, 1, 1000, OrderFee.Zero, message: "OrderEvent2")
            };
            var orders = new List<Order> { new MarketOrder(btcusd, 1000, DateTime.UtcNow, "ExpensiveOrder") { Id = 1 } };

            var packet1 = new AlphaResultPacket("1", 1, insights: insights);
            var packet2 = new AlphaResultPacket("1", 1, orders: orders);
            var packet3 = new AlphaResultPacket("1", 1, orderEvents: orderEvents);

            var result = new List<AlphaResultPacket> { packet1, packet2, packet3 }.Batch();

            Assert.AreEqual(2, result.Insights.Count);
            Assert.AreEqual(2, result.OrderEvents.Count);
            Assert.AreEqual(1, result.Orders.Count);

            Assert.IsTrue(result.Insights.SequenceEqual(insights));
            Assert.IsTrue(result.OrderEvents.SequenceEqual(orderEvents));
            Assert.IsTrue(result.Orders.SequenceEqual(orders));

            Assert.IsNull(new List<AlphaResultPacket>().Batch());
        }

        [Test]
        public void BatchAlphaResultPacketDuplicateOrder()
        {
            var btcusd = Symbol.Create("BTCUSD", SecurityType.Crypto, Market.Coinbase);
            var orders = new List<Order>
            {
                new MarketOrder(btcusd, 1000, DateTime.UtcNow, "ExpensiveOrder") { Id = 1 },
                new MarketOrder(btcusd, 100, DateTime.UtcNow, "ExpensiveOrder") { Id = 2 },
                new MarketOrder(btcusd, 2000, DateTime.UtcNow, "ExpensiveOrder") { Id = 1 },
                new MarketOrder(btcusd, 10, DateTime.UtcNow, "ExpensiveOrder") { Id = 3 },
                new MarketOrder(btcusd, 3000, DateTime.UtcNow, "ExpensiveOrder") { Id = 1 }
            };
            var orders2 = new List<Order>
            {
                new MarketOrder(btcusd, 200, DateTime.UtcNow, "ExpensiveOrder") { Id = 2 },
                new MarketOrder(btcusd, 20, DateTime.UtcNow, "ExpensiveOrder") { Id = 3 }
            };

            var packet1 = new AlphaResultPacket("1", 1, orders: orders);
            var packet2 = new AlphaResultPacket("1", 1, orders: orders2);

            var result = new List<AlphaResultPacket> { packet1, packet2 }.Batch();

            // we expect just 1 order instance per order id
            Assert.AreEqual(3, result.Orders.Count);
            Assert.IsTrue(result.Orders.Any(order => order.Id == 1 && order.Quantity == 3000));
            Assert.IsTrue(result.Orders.Any(order => order.Id == 2 && order.Quantity == 200));
            Assert.IsTrue(result.Orders.Any(order => order.Id == 3 && order.Quantity == 20));

            var expected = new List<Order> { orders[4], orders2[0], orders2[1] };
            Assert.IsTrue(result.Orders.SequenceEqual(expected));
        }

        [Test]
        public void SeriesIsNotEmpty()
        {
            var series = new Series("SadSeries")
            { Values = new List<ISeriesPoint> { new ChartPoint(1, 1) } };

            Assert.IsFalse(series.IsEmpty());
        }

        [Test]
        public void SeriesIsEmpty()
        {
            Assert.IsTrue((new Series("Cat")).IsEmpty());
        }

        [Test]
        public void ChartIsEmpty()
        {
            Assert.IsTrue((new Chart("HappyChart")).IsEmpty());
        }

        [Test]
        public void ChartIsEmptyWithEmptySeries()
        {
            Assert.IsTrue((new Chart("HappyChart")
            { Series = new Dictionary<string, BaseSeries> { { "SadSeries", new Series("SadSeries") } } }).IsEmpty());
        }

        [Test]
        public void ChartIsNotEmptyWithNonEmptySeries()
        {
            var series = new Series("SadSeries")
            { Values = new List<ISeriesPoint> { new ChartPoint(1, 1) } };

            Assert.IsFalse((new Chart("HappyChart")
            { Series = new Dictionary<string, BaseSeries> { { "SadSeries", series } } }).IsEmpty());
        }

        [Test]
        public void IsSubclassOfGenericWorksWorksForNonGenericType()
        {
            Assert.IsTrue(typeof(Derived2).IsSubclassOfGeneric(typeof(Derived1)));
        }

        [Test]
        public void IsSubclassOfGenericWorksForGenericTypeWithParameter()
        {
            Assert.IsTrue(typeof(Derived1).IsSubclassOfGeneric(typeof(Super<int>)));
            Assert.IsFalse(typeof(Derived1).IsSubclassOfGeneric(typeof(Super<bool>)));
        }

        [Test]
        public void IsSubclassOfGenericWorksForGenericTypeDefinitions()
        {
            Assert.IsTrue(typeof(Derived1).IsSubclassOfGeneric(typeof(Super<>)));
            Assert.IsTrue(typeof(Derived2).IsSubclassOfGeneric(typeof(Super<>)));
        }

        [Test]
        public void DateTimeRoundDownFullDayDoesntRoundDownByDay()
        {
            var date = new DateTime(2000, 01, 01);
            var rounded = date.RoundDown(TimeSpan.FromDays(1));
            Assert.AreEqual(date, rounded);
        }

        [Test]
        public void GetBetterTypeNameHandlesRecursiveGenericTypes()
        {
            var type = typeof(Dictionary<List<int>, Dictionary<int, string>>);
            const string expected = "Dictionary<List<Int32>, Dictionary<Int32, String>>";
            var actual = type.GetBetterTypeName();
            Assert.AreEqual(expected, actual);
        }

        [Test]
        public void ExchangeRoundDownSkipsWeekends()
        {
            var time = new DateTime(2015, 05, 02, 18, 01, 00);
            var expected = new DateTime(2015, 05, 01);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.FXCM, null, SecurityType.Forex);
            var exchangeRounded = time.ExchangeRoundDown(Time.OneDay, hours, false);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        public void ExchangeRoundDownHandlesMarketOpenTime()
        {
            var time = new DateTime(2016, 1, 25, 9, 31, 0);
            var expected = time.Date;
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, null, SecurityType.Equity);
            var exchangeRounded = time.ExchangeRoundDown(Time.OneDay, hours, false);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        public void ConvertToSkipsDiscontinuitiesBecauseOfDaylightSavingsStart_AddingOneHour()
        {
            var expected = new DateTime(2014, 3, 9, 3, 0, 0);
            var time = new DateTime(2014, 3, 9, 2, 0, 0).ConvertTo(TimeZones.NewYork, TimeZones.NewYork);
            var time2 = new DateTime(2014, 3, 9, 2, 0, 1).ConvertTo(TimeZones.NewYork, TimeZones.NewYork);
            Assert.AreEqual(expected, time);
            Assert.AreEqual(expected, time2);
        }

        [Test]
        public void ConvertToIgnoreDaylightSavingsEnd_SubtractingOneHour()
        {
            var time1Expected = new DateTime(2014, 11, 2, 1, 59, 59);
            var time2Expected = new DateTime(2014, 11, 2, 2, 0, 0);
            var time3Expected = new DateTime(2014, 11, 2, 2, 0, 1);
            var time1 = time1Expected.ConvertTo(TimeZones.NewYork, TimeZones.NewYork);
            var time2 = time2Expected.ConvertTo(TimeZones.NewYork, TimeZones.NewYork);
            var time3 = time3Expected.ConvertTo(TimeZones.NewYork, TimeZones.NewYork);

            Assert.AreEqual(time1Expected, time1);
            Assert.AreEqual(time2Expected, time2);
            Assert.AreEqual(time3Expected, time3);
        }

        [Test]
        public void ExchangeRoundDownInTimeZoneSkipsWeekends()
        {
            // moment before EST market open in UTC (time + one day)
            var time = new DateTime(2017, 10, 01, 9, 29, 59).ConvertToUtc(TimeZones.NewYork);
            var expected = new DateTime(2017, 09, 29).ConvertFromUtc(TimeZones.NewYork);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.USA, null, SecurityType.Equity);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneDay, hours, TimeZones.Utc, false);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        // This unit test reproduces a fixed infinite loop situation, due to a daylight saving time change, in ExchangeRoundDownInTimeZone, GH issue 2368.
        public void ExchangeRoundDownInTimeZoneCorrectValuesAroundDaylightTimeChanges_AddingOneHour_UTC()
        {
            var time = new DateTime(2014, 3, 9, 16, 0, 1);
            var expected = new DateTime(2014, 3, 7, 16, 0, 0);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Oanda, null, SecurityType.Forex);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneHour, hours, TimeZones.Utc, false);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        // This unit test reproduces a fixed infinite loop situation, due to a daylight saving time change, in ExchangeRoundDownInTimeZone, GH issue 2368.
        public void ExchangeRoundDownInTimeZoneCorrectValuesAroundDaylightTimeChanges_SubtractingOneHour_UTC()
        {
            var time = new DateTime(2014, 11, 2, 2, 0, 1);
            var expected = new DateTime(2014, 10, 31, 16, 0, 0);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Oanda, null, SecurityType.Forex);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneHour, hours, TimeZones.Utc, false);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        public void ExchangeRoundDownInTimeZoneCorrectValuesAroundDaylightTimeChanges_AddingOneHour_ExtendedHours_UTC()
        {
            var time = new DateTime(2014, 3, 9, 2, 0, 1);
            var expected = new DateTime(2014, 3, 9, 2, 0, 0);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Coinbase, null, SecurityType.Crypto);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneHour, hours, TimeZones.Utc, true);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        public void ExchangeRoundDownInTimeZoneCorrectValuesAroundDaylightTimeChanges_SubtractingOneHour_ExtendedHours_UTC()
        {
            var time = new DateTime(2014, 11, 2, 2, 0, 1);
            var expected = new DateTime(2014, 11, 2, 2, 0, 0);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Coinbase, null, SecurityType.Crypto);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneHour, hours, TimeZones.Utc, true);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        // We assert the behavior of noda time convert to utc around daylight saving start and end
        // Even though start and end in exchange TZ are 1.01:00:00 long (1 day & 1 hour) in utc it's always 1 day
        public void ConvertToUtcAndDayLightSavings()
        {
            {
                // daylight savings starts
                var start = new DateTime(2011, 3, 12, 19, 0, 0);
                var end = new DateTime(2011, 3, 13, 20, 0, 0);

                var utcStart = start.ConvertToUtc(TimeZones.NewYork);
                var utcEnd = end.ConvertToUtc(TimeZones.NewYork);
                Assert.AreEqual(Time.OneDay, utcEnd - utcStart);
            }
            {
                // daylight savings ends
                var start = new DateTime(2011, 11, 5, 20, 0, 0);
                var end = new DateTime(2011, 11, 6, 19, 0, 0);

                var utcStart = start.ConvertToUtc(TimeZones.NewYork);
                var utcEnd = end.ConvertToUtc(TimeZones.NewYork);
                Assert.AreEqual(Time.OneDay, utcEnd - utcStart);
            }
        }

        [Test]
        // this unit test reproduces a fixed infinite loop situation, due to a daylight saving time change, GH issue 3707.
        public void RoundDownInTimeZoneAroundDaylightTimeChanges()
        {
            // sydney time advanced Sunday, 6 October 2019, 02:00:00 clocks were turned forward 1 hour to
            // Sunday, 6 October 2019, 03:00:00 local daylight time instead.
            var timeAt = new DateTime(2019, 10, 6, 10, 0, 0);
            var expected = new DateTime(2019, 10, 5, 10, 0, 0);

            var exchangeRoundedAt = timeAt.RoundDownInTimeZone(Time.OneDay, TimeZones.Sydney, TimeZones.Utc);
            // even though there is an entire 'roundingInterval' unit (1 day) between 'timeAt' and 'expected' round down
            // is affected by daylight savings and rounds down the timeAt
            Assert.AreEqual(expected, exchangeRoundedAt);

            timeAt = new DateTime(2019, 10, 7, 10, 0, 0);
            expected = new DateTime(2019, 10, 6, 11, 0, 0);

            exchangeRoundedAt = timeAt.RoundDownInTimeZone(Time.OneDay, TimeZones.Sydney, TimeZones.Utc);
            Assert.AreEqual(expected, exchangeRoundedAt);
        }

        [Test]
        public void RoundDownInTimeZoneReturnsCorrectValuesAroundDaylightTimeChanges_AddingOneHour_UTC()
        {
            var timeAt = new DateTime(2014, 3, 9, 2, 0, 0);
            var timeAfter = new DateTime(2014, 3, 9, 2, 0, 1);
            var timeBefore = new DateTime(2014, 3, 9, 1, 59, 59);
            var timeAfterDaylightTimeChanges = new DateTime(2014, 3, 9, 3, 0, 0);

            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Oanda, null, SecurityType.Forex);

            var exchangeRoundedAt = timeAt.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.Utc);
            var exchangeRoundedAfter = timeAfter.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.Utc);
            var exchangeRoundedBefore = timeBefore.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.Utc);
            var exchangeRoundedAfterDaylightTimeChanges = timeAfterDaylightTimeChanges.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.Utc);

            var expected = new DateTime(2014, 3, 9, 3, 0, 0);
            Assert.AreEqual(expected, exchangeRoundedAt);
            Assert.AreEqual(expected, exchangeRoundedAfter);
            Assert.AreEqual(timeBefore, exchangeRoundedBefore);
            Assert.AreEqual(expected, exchangeRoundedAfterDaylightTimeChanges);
        }

        [Test]
        public void RoundDownInTimeZoneReturnsCorrectValuesAroundDaylightTimeChanges_SubtractingOneHour_UTC()
        {
            var timeAt = new DateTime(2014, 11, 2, 2, 0, 0);
            var timeAfter = new DateTime(2014, 11, 2, 2, 0, 1);
            var timeBefore = new DateTime(2014, 11, 2, 1, 59, 59);
            var timeAfterDaylightTimeChanges = new DateTime(2014, 11, 2, 3, 0, 0);

            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Oanda, null, SecurityType.Forex);

            var exchangeRoundedAt = timeAt.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.Utc);
            var exchangeRoundedAfter = timeAfter.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.Utc);
            var exchangeRoundedBefore = timeBefore.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.Utc);
            var exchangeRoundedAfterDaylightTimeChanges = timeAfterDaylightTimeChanges.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.Utc);

            Assert.AreEqual(timeAt, exchangeRoundedAt);
            Assert.AreEqual(timeAfter, exchangeRoundedAfter);
            Assert.AreEqual(timeBefore, exchangeRoundedBefore);
            Assert.AreEqual(timeAfterDaylightTimeChanges, exchangeRoundedAfterDaylightTimeChanges);
        }

        [Test]
        public void ExchangeRoundDownInTimeZoneCorrectValuesAroundDaylightTimeChanges_AddingOneHour_NewYork()
        {
            var time = new DateTime(2014, 3, 9, 16, 0, 1);
            var expected = new DateTime(2014, 3, 7, 16, 0, 0);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Oanda, null, SecurityType.Forex);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneHour, hours, TimeZones.NewYork, false);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        public void ExchangeRoundDownInTimeZoneCorrectValuesAroundDaylightTimeChanges_SubtractingOneHour_NewYork()
        {
            var time = new DateTime(2014, 11, 2, 2, 0, 1);
            var expected = new DateTime(2014, 10, 31, 16, 0, 0);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Oanda, null, SecurityType.Forex);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneHour, hours, TimeZones.NewYork, false);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        public void ExchangeRoundDownInTimeZoneCorrectValuesAroundDaylightTimeChanges_AddingOneHour_ExtendedHours_NewYork()
        {
            var time = new DateTime(2014, 3, 9, 2, 0, 1);
            var expected = new DateTime(2014, 3, 9, 2, 0, 0);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Coinbase, null, SecurityType.Crypto);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneHour, hours, TimeZones.NewYork, true);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        public void ExchangeRoundDownInTimeZoneCorrectValuesAroundDaylightTimeChanges_SubtractingOneHour_ExtendedHours_NewYork()
        {
            var time = new DateTime(2014, 11, 2, 2, 0, 1);
            var expected = new DateTime(2014, 11, 2, 2, 0, 0);
            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Coinbase, null, SecurityType.Crypto);
            var exchangeRounded = time.ExchangeRoundDownInTimeZone(Time.OneHour, hours, TimeZones.NewYork, true);
            Assert.AreEqual(expected, exchangeRounded);
        }

        [Test]
        public void RoundDownInTimeZoneReturnsCorrectValuesAroundDaylightTimeChanges_AddingOneHour_NewYork()
        {
            var timeAt = new DateTime(2014, 3, 9, 2, 0, 0);
            var timeAfter = new DateTime(2014, 3, 9, 2, 0, 1);
            var timeBefore = new DateTime(2014, 3, 9, 1, 59, 59);
            var timeAfterDaylightTimeChanges = new DateTime(2014, 3, 9, 3, 0, 0);

            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Oanda, null, SecurityType.Forex);

            var exchangeRoundedAt = timeAt.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.NewYork);
            var exchangeRoundedAfter = timeAfter.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.NewYork);
            var exchangeRoundedBefore = timeBefore.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.NewYork);
            var exchangeRoundedAfterDaylightTimeChanges = timeAfterDaylightTimeChanges.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.NewYork);

            var expected = new DateTime(2014, 3, 9, 3, 0, 0);
            Assert.AreEqual(expected, exchangeRoundedAt);
            Assert.AreEqual(expected, exchangeRoundedAfter);
            Assert.AreEqual(timeBefore, exchangeRoundedBefore);
            Assert.AreEqual(expected, exchangeRoundedAfterDaylightTimeChanges);
        }

        [Test]
        public void RoundDownInTimeZoneReturnsCorrectValuesAroundDaylightTimeChanges_SubtractingOneHour_NewYork()
        {
            var timeAt = new DateTime(2014, 11, 2, 2, 0, 0);
            var timeAfter = new DateTime(2014, 11, 2, 2, 0, 1);
            var timeBefore = new DateTime(2014, 11, 2, 1, 59, 59);
            var timeAfterDaylightTimeChanges = new DateTime(2014, 11, 2, 3, 0, 0);

            var hours = MarketHoursDatabase.FromDataFolder().GetExchangeHours(Market.Oanda, null, SecurityType.Forex);

            var exchangeRoundedAt = timeAt.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.NewYork);
            var exchangeRoundedAfter = timeAfter.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.NewYork);
            var exchangeRoundedBefore = timeBefore.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.NewYork);
            var exchangeRoundedAfterDaylightTimeChanges = timeAfterDaylightTimeChanges.RoundDownInTimeZone(Time.OneSecond, hours.TimeZone, TimeZones.NewYork);

            Assert.AreEqual(timeAt, exchangeRoundedAt);
            Assert.AreEqual(timeAfter, exchangeRoundedAfter);
            Assert.AreEqual(timeBefore, exchangeRoundedBefore);
            Assert.AreEqual(timeAfterDaylightTimeChanges, exchangeRoundedAfterDaylightTimeChanges);
        }

        [Test]
        public void ConvertsInt32FromString()
        {
            const string input = "12345678";
            var value = input.ToInt32();
            Assert.AreEqual(12345678, value);
        }

        [Test]
        public void ConvertsInt32FromStringWithDecimalTruncation()
        {
            const string input = "12345678.9";
            var value = input.ToInt32();
            Assert.AreEqual(12345678, value);
        }

        [Test]
        public void ConvertsInt64FromString()
        {
            const string input = "12345678900";
            var value = input.ToInt64();
            Assert.AreEqual(12345678900, value);
        }

        [Test]
        public void ConvertsInt64FromStringWithDecimalTruncation()
        {
            const string input = "12345678900.12";
            var value = input.ToInt64();
            Assert.AreEqual(12345678900, value);
        }

        [Test]
        public void ToCsvDataParsesCorrectly()
        {
            var csv = "\"hello\",\"world\"".ToCsvData();
            Assert.AreEqual(2, csv.Count);
            Assert.AreEqual("\"hello\"", csv[0]);
            Assert.AreEqual("\"world\"", csv[1]);

            var csv2 = "1,2,3,4".ToCsvData();
            Assert.AreEqual(4, csv2.Count);
            Assert.AreEqual("1", csv2[0]);
            Assert.AreEqual("2", csv2[1]);
            Assert.AreEqual("3", csv2[2]);
            Assert.AreEqual("4", csv2[3]);
        }

        [Test]
        public void ToCsvDataParsesEmptyFinalValue()
        {
            var line = "\"hello\",world,";
            var csv = line.ToCsvData();

            Assert.AreEqual(3, csv.Count);
            Assert.AreEqual("\"hello\"", csv[0]);
            Assert.AreEqual("hello", csv[0].Trim('"'));
            Assert.AreEqual("world", csv[1]);
            Assert.AreEqual(string.Empty, csv[2]);
        }

        [Test]
        public void ToCsvDataParsesEmptyValue()
        {
            Assert.AreEqual(string.Empty, string.Empty.ToCsvData()[0]);
        }

        [Test]
        public void ConvertsDecimalFromString()
        {
            const string input = "123.45678";
            var value = input.ToDecimal();
            Assert.AreEqual(123.45678m, value);
        }

        [Test]
        public void ConvertsDecimalFromStringWithExtraWhiteSpace()
        {
            const string input = " 123.45678 ";
            var value = input.ToDecimal();
            Assert.AreEqual(123.45678m, value);
        }

        [Test]
        public void ConvertsDecimalFromIntStringWithExtraWhiteSpace()
        {
            const string input = " 12345678 ";
            var value = input.ToDecimal();
            Assert.AreEqual(12345678m, value);
        }

        [Test]
        public void ConvertsZeroDecimalFromString()
        {
            const string input = "0.45678";
            var value = input.ToDecimal();
            Assert.AreEqual(0.45678m, value);
        }

        [Test]
        public void ConvertsOneNumberDecimalFromString()
        {
            const string input = "1.45678";
            var value = input.ToDecimal();
            Assert.AreEqual(1.45678m, value);
        }

        [Test]
        public void ConvertsZeroDecimalValueFromString()
        {
            const string input = "0";
            var value = input.ToDecimal();
            Assert.AreEqual(0m, value);
        }

        [Test]
        public void ConvertsEmptyDecimalValueFromString()
        {
            const string input = "";
            var value = input.ToDecimal();
            Assert.AreEqual(0m, value);
        }

        [Test]
        public void ConvertsNegativeDecimalFromString()
        {
            const string input = "-123.45678";
            var value = input.ToDecimal();
            Assert.AreEqual(-123.45678m, value);
        }

        [Test]
        public void ConvertsNegativeDecimalFromStringWithExtraWhiteSpace()
        {
            const string input = " -123.45678 ";
            var value = input.ToDecimal();
            Assert.AreEqual(-123.45678m, value);
        }

        [Test]
        public void ConvertsNegativeDecimalFromIntStringWithExtraWhiteSpace()
        {
            const string input = " -12345678 ";
            var value = input.ToDecimal();
            Assert.AreEqual(-12345678m, value);
        }

        [Test]
        public void ConvertsNegativeZeroDecimalFromString()
        {
            const string input = "-0.45678";
            var value = input.ToDecimal();
            Assert.AreEqual(-0.45678m, value);
        }

        [Test]
        public void ConvertsNegativeOneNumberDecimalFromString()
        {
            const string input = "-1.45678";
            var value = input.ToDecimal();
            Assert.AreEqual(-1.45678m, value);
        }

        [Test]
        public void ConvertsNegativeZeroDecimalValueFromString()
        {
            const string input = "-0";
            var value = input.ToDecimal();
            Assert.AreEqual(-0m, value);
        }

        [TestCase("1.23%", 0.0123d)]
        [TestCase("-1.23%", -0.0123d)]
        [TestCase("31.2300%", 0.3123d)]
        [TestCase("20%", 0.2d)]
        [TestCase("-20%", -0.2d)]
        [TestCase("220%", 2.2d)]
        public void ConvertsPercent(string input, double expected)
        {
            Assert.AreEqual(new decimal(expected), input.ToNormalizedDecimal());
        }

        [Test]
        public void ConvertsTimeSpanFromString()
        {
            const string input = "16:00";
            var timespan = input.ConvertTo<TimeSpan>();
            Assert.AreEqual(TimeSpan.FromHours(16), timespan);
        }

        [Test]
        public void ConvertsDictionaryFromString()
        {
            var expected = new Dictionary<string, int> { { "a", 1 }, { "b", 2 } };
            var input = JsonConvert.SerializeObject(expected);
            var actual = input.ConvertTo<Dictionary<string, int>>();
            CollectionAssert.AreEqual(expected, actual);
        }

        [Test]
        public void DictionaryAddsItemToExistsList()
        {
            const int key = 0;
            var list = new List<int> { 1, 2 };
            var dictionary = new Dictionary<int, List<int>> { { key, list } };
            Extensions.Add(dictionary, key, 3);
            Assert.AreEqual(3, list.Count);
            Assert.AreEqual(3, list[2]);
        }

        [Test]
        public void DictionaryAddCreatesNewList()
        {
            const int key = 0;
            var dictionary = new Dictionary<int, List<int>>();
            Extensions.Add(dictionary, key, 1);
            Assert.IsTrue(dictionary.ContainsKey(key));
            var list = dictionary[key];
            Assert.AreEqual(1, list.Count);
            Assert.AreEqual(1, list[0]);
        }

        [Test]
        public void SafeDecimalCasts()
        {
            var input = 2d;
            var output = input.SafeDecimalCast();
            Assert.AreEqual(2m, output);
        }

        [Test]
        public void SafeDecimalCastRespectsUpperBound()
        {
            var input = (double)decimal.MaxValue;
            var output = input.SafeDecimalCast();
            Assert.AreEqual(decimal.MaxValue, output);
        }

        [Test]
        public void SafeDecimalCastRespectsLowerBound()
        {
            var input = (double)decimal.MinValue;
            var output = input.SafeDecimalCast();
            Assert.AreEqual(decimal.MinValue, output);
        }

        [TestCase(Language.CSharp, double.NaN)]
        [TestCase(Language.Python, double.NaN)]
        [TestCase(Language.CSharp, double.NegativeInfinity)]
        [TestCase(Language.Python, double.NegativeInfinity)]
        [TestCase(Language.CSharp, double.PositiveInfinity)]
        [TestCase(Language.Python, double.PositiveInfinity)]
        public void SafeDecimalCastThrowsArgumentException(Language language, double number)
        {
            if (language == Language.CSharp)
            {
                Assert.Throws<ArgumentException>(() => number.SafeDecimalCast());
                return;
            }

            using (Py.GIL())
            {
                var pyNumber = number.ToPython();
                var csNumber = pyNumber.As<double>();
                Assert.Throws<ArgumentException>(() => csNumber.SafeDecimalCast());
            }
        }

        [Test]
        [TestCase(1.200, "1.2")]
        [TestCase(1200, "1200")]
        [TestCase(123.456, "123.456")]
        public void NormalizeDecimalReturnsNoTrailingZeros(decimal input, string expectedOutput)
        {
            var output = input.Normalize();
            Assert.AreEqual(expectedOutput, output.ToStringInvariant());
        }

        [TestCase("0.000025", "0.000025")]
        [TestCase("12.3333333333", "12.33333")]
        [TestCase("999.99999", "1000")]
        [TestCase("1000.123456", "1000.1235")]
        [TestCase("12345678.91", "12345678.91")]
        public void SmartRoundingIsSymmetric(string input, string expectedOutput)
        {
            var value = input.ToDecimal();
            Assert.AreEqual(expectedOutput, value.SmartRounding().ToStringInvariant());
            Assert.AreEqual("-" + expectedOutput, (-value).SmartRounding().ToStringInvariant());
        }

        [TestCase(0.072842, "0.072842")]
        [TestCase(7.5819999, "7.58")]
        [TestCase(54.1119999, "54.1")]
        [TestCase(1152280.01234568423, "1152280")]
        public void SmartRoundingShort(decimal input, string expectedOutput)
        {
            var output = input.SmartRoundingShort().ToStringInvariant();
            Assert.AreEqual(expectedOutput, output);
        }

        [Test]
        [TestCase(0.072842, 3, "0.0728")]
        [TestCase(0.0019999, 2, "0.0020")]
        [TestCase(0.01234568423, 6, "0.0123457")]
        public void RoundToSignificantDigits(decimal input, int digits, string expectedOutput)
        {
            var output = input.RoundToSignificantDigits(digits).ToStringInvariant();
            Assert.AreEqual(expectedOutput, output);
        }

        [Test]
        public void RoundsDownInTimeZone()
        {
            var dataTimeZone = TimeZones.Utc;
            var exchangeTimeZone = TimeZones.EasternStandard;
            var time = new DateTime(2000, 01, 01).ConvertTo(dataTimeZone, exchangeTimeZone);
            var roundedTime = time.RoundDownInTimeZone(Time.OneDay, exchangeTimeZone, dataTimeZone);
            Assert.AreEqual(time, roundedTime);
        }

        [Test]
        public void GetStringBetweenCharsTests()
        {
            const string expected = "python3.6";

            // Different character cases
            var input = "[ python3.6 ]";
            var actual = input.GetStringBetweenChars('[', ']');
            Assert.AreEqual(expected, actual);

            input = "[ python3.6 ] [ python2.7 ]";
            actual = input.GetStringBetweenChars('[', ']');
            Assert.AreEqual(expected, actual);

            input = "[ python2.7 [ python3.6 ] ]";
            actual = input.GetStringBetweenChars('[', ']');
            Assert.AreEqual(expected, actual);

            // Same character cases
            input = "\'python3.6\'";
            actual = input.GetStringBetweenChars('\'', '\'');
            Assert.AreEqual(expected, actual);

            input = "\' python3.6 \' \' python2.7 \'";
            actual = input.GetStringBetweenChars('\'', '\'');
            Assert.AreEqual(expected, actual);

            // In this case, it is not equal
            input = "\' python2.7 \' python3.6 \' \'";
            actual = input.GetStringBetweenChars('\'', '\'');
            Assert.AreNotEqual(expected, actual);
        }

        [Test]
        public void PyObjectTryConvertQuoteBar()
        {
            // Wrap a QuoteBar around a PyObject and convert it back
            var value = ConvertToPyObject(new QuoteBar());

            QuoteBar quoteBar;
            var canConvert = value.TryConvert(out quoteBar);
            Assert.IsTrue(canConvert);
            Assert.IsNotNull(quoteBar);
            Assert.IsAssignableFrom<QuoteBar>(quoteBar);
        }

        [Test]
        public void PyObjectTryConvertSMA()
        {
            // Wrap a SimpleMovingAverage around a PyObject and convert it back
            var value = ConvertToPyObject(new SimpleMovingAverage(14));

            IndicatorBase<IndicatorDataPoint> indicatorBaseDataPoint;
            var canConvert = value.TryConvert(out indicatorBaseDataPoint);
            Assert.IsTrue(canConvert);
            Assert.IsNotNull(indicatorBaseDataPoint);
            Assert.IsAssignableFrom<SimpleMovingAverage>(indicatorBaseDataPoint);
        }

        [Test]
        public void PyObjectTryConvertATR()
        {
            // Wrap an AverageTrueRange around a PyObject and convert it back
            var value = ConvertToPyObject(new AverageTrueRange(14, MovingAverageType.Simple));

            IndicatorBase<IBaseDataBar> indicatorBaseDataBar;
            var canConvert = value.TryConvert(out indicatorBaseDataBar);
            Assert.IsTrue(canConvert);
            Assert.IsNotNull(indicatorBaseDataBar);
            Assert.IsAssignableFrom<AverageTrueRange>(indicatorBaseDataBar);
        }

        [Test]
        public void PyObjectTryConvertAD()
        {
            // Wrap an AccumulationDistribution around a PyObject and convert it back
            var value = ConvertToPyObject(new AccumulationDistribution("AD"));

            IndicatorBase<TradeBar> indicatorBaseTradeBar;
            var canConvert = value.TryConvert(out indicatorBaseTradeBar);
            Assert.IsTrue(canConvert);
            Assert.IsNotNull(indicatorBaseTradeBar);
            Assert.IsAssignableFrom<AccumulationDistribution>(indicatorBaseTradeBar);
        }

        [Test]
        public void PyObjectTryConvertCustomCSharpData()
        {
            // Wrap custom C# data around a PyObject and convert it back
            var value = ConvertToPyObject(new CustomData());

            BaseData baseData;
            var canConvert = value.TryConvert(out baseData);
            Assert.IsTrue(canConvert);
            Assert.IsNotNull(baseData);
            Assert.IsAssignableFrom<CustomData>(baseData);
        }

        [Test]
        public void PyObjectTryConvertPythonClass()
        {
            PyObject value;
            using (Py.GIL())
            {
                // Try to convert a python class which inherits from a C# object
                value = PyModule.FromString("testModule",
                    @"
from AlgorithmImports import *

class Test(PythonData):
    def __init__(self):
        return 0;").GetAttr("Test");
            }

            Type type;
            bool canConvert = value.TryConvert(out type, true);
            Assert.IsTrue(canConvert);
        }

        [Test]
        public void PyObjectTryConvertSymbolArray()
        {
            using (Py.GIL())
            {
                // Wrap a Symbol Array around a PyObject and convert it back
                using PyObject value = new PyList(new[] { Symbols.SPY.ToPython(), Symbols.AAPL.ToPython() });


                Symbol[] symbols;
                var canConvert = value.TryConvert(out symbols);
                Assert.IsTrue(canConvert);
                Assert.IsNotNull(symbols);
                Assert.IsAssignableFrom<Symbol[]>(symbols);
            }
        }

        [Test]
        public void PyObjectTryConvertFailCSharp()
        {
            // Try to convert an AccumulationDistribution as a QuoteBar
            var value = ConvertToPyObject(new AccumulationDistribution("AD"));

            QuoteBar quoteBar;
            bool canConvert = value.TryConvert(out quoteBar);
            Assert.IsFalse(canConvert);
            Assert.IsNull(quoteBar);
        }

        [Test]
        public void PyObjectTryConvertFailPython()
        {
            using (Py.GIL())
            {
                // Try to convert a python object as an IndicatorBase<TradeBar>
                using var locals = new PyDict();
                PythonEngine.Exec("class A:\n    pass", null, locals);
                var value = locals.GetItem("A").Invoke();

                IndicatorBase<TradeBar> indicatorBaseTradeBar;
                bool canConvert = value.TryConvert(out indicatorBaseTradeBar);
                Assert.IsFalse(canConvert);
                Assert.IsNull(indicatorBaseTradeBar);
            }
        }

        [Test]
        public void PyObjectTryConvertFailPythonClass()
        {
            PyObject value;
            using (Py.GIL())
            {
                // Try to convert a python class which inherits from a C# object
                value = PyModule.FromString("testModule",
                    @"
from AlgorithmImports import *

class Test(PythonData):
    def __init__(self):
        return 0;").GetAttr("Test");
            }

            Type type;
            bool canConvert = value.TryConvert(out type);
            Assert.IsFalse(canConvert);
        }

        [Test]
        [TestCase("coarseSelector = lambda coarse: [ x.Symbol for x in coarse if x.Price % 2 == 0 ]")]
        [TestCase("def coarseSelector(coarse): return [ x.Symbol for x in coarse if x.Price % 2 == 0 ]")]
        public void PyObjectTryConvertToFunc(string code)
        {
            Func<IEnumerable<CoarseFundamental>, Symbol[]> coarseSelector;

            using (Py.GIL())
            {
                using var locals = new PyDict();
                PythonEngine.Exec(code, null, locals);
                var pyObject = locals.GetItem("coarseSelector");
                pyObject.TryAs(out coarseSelector);
            }

            var coarse = Enumerable
                .Range(0, 9)
                .Select(x => new CoarseFundamental { Symbol = Symbol.Create(x.ToStringInvariant(), SecurityType.Equity, Market.USA), Value = x });

            var symbols = coarseSelector(coarse);

            Assert.AreEqual(5, symbols.Length);
            foreach (var symbol in symbols)
            {
                var price = symbol.Value.ConvertInvariant<int>();
                Assert.AreEqual(0, price % 2);
            }
        }

        [Test]
        public void PyObjectTryConvertToAction1()
        {
            Action<int> action;

            using (Py.GIL())
            {
                using var locals = new PyDict();
                PythonEngine.Exec("def raise_number(a): raise ValueError(a)", null, locals);
                var pyObject = locals.GetItem("raise_number");
                pyObject.TryAs(out action);
            }

            try
            {
                action(2);
                Assert.Fail();
            }
            catch (PythonException e)
            {
                Assert.AreEqual($"{2}", e.Message);
            }
        }

        [Test]
        public void CSharpSelectorFunctionIsNotConverted()
        {
            using (Py.GIL())
            {
                var tradebarSelectorPyObject = Field.Volume.ToPython();
                var quotebarSelectorPyObject = Field.BidClose.ToPython();
                var tradebarResult = tradebarSelectorPyObject.TryAs<Func<IBaseData, decimal>>(out var tradebarCSharpSelector);
                var quotebarResult = quotebarSelectorPyObject.TryAs<Func<IBaseData, decimal>>(out var quotebarCSharpSelector);
                Assert.IsTrue(tradebarResult);
                Assert.IsTrue(quotebarResult);
                Assert.IsTrue(ReferenceEquals(Field.Volume, tradebarCSharpSelector));
                Assert.IsTrue(ReferenceEquals(Field.BidClose, quotebarCSharpSelector));
            }
        }

        [Test]
        public void PyObjectTryConvertToAction2()
        {
            Action<int, decimal> action;

            using (Py.GIL())
            {
                using var locals = new PyDict();
                PythonEngine.Exec("def raise_number(a, b): raise ValueError(a * b)", null, locals);
                var pyObject = locals.GetItem("raise_number");
                pyObject.TryAs(out action);
            }

            try
            {
                action(2, 3m);
                Assert.Fail();
            }
            catch (PythonException e)
            {
                Assert.AreEqual("6.0", e.Message);
            }
        }

        [Test]
        public void PyObjectTryConvertToNonDelegateFail()
        {
            using (Py.GIL())
            {
                using var locals = new PyDict();
                PythonEngine.Exec("def raise_number(a, b): raise ValueError(a * b)", null, locals);
                var pyObject = locals.GetItem("raise_number");
                Assert.IsFalse(pyObject.TryAs(out int _));
            }
        }

        [Test]
        public void PyObjectStringConvertToSymbolEnumerable()
        {
            SymbolCache.Clear();
            SymbolCache.Set("SPY", Symbols.SPY);

            IEnumerable<Symbol> symbols;
            using (Py.GIL())
            {
                using var pyString = new PyString("SPY");
                symbols = pyString.ConvertToSymbolEnumerable();
                Assert.AreEqual(Symbols.SPY, symbols.Single());
            }
        }

        [Test]
        public void PyObjectStringListConvertToSymbolEnumerable()
        {
            SymbolCache.Clear();
            SymbolCache.Set("SPY", Symbols.SPY);

            IEnumerable<Symbol> symbols;
            using (Py.GIL())
            {
                using var pyList = new PyList(new[] { "SPY".ToPython() });
                symbols = pyList.ConvertToSymbolEnumerable();
                Assert.AreEqual(Symbols.SPY, symbols.Single());
            }
        }

        [Test]
        public void PyObjectSymbolConvertToSymbolEnumerable()
        {
            IEnumerable<Symbol> symbols;
            using (Py.GIL())
            {
                symbols = Symbols.SPY.ToPython().ConvertToSymbolEnumerable();
            }

            Assert.AreEqual(Symbols.SPY, symbols.Single());
        }

        [Test]
        public void PyObjectSymbolListConvertToSymbolEnumerable()
        {
            IEnumerable<Symbol> symbols;
            using (Py.GIL())
            {
                using var pyList = new PyList(new[] { Symbols.SPY.ToPython() });
                symbols = pyList.ConvertToSymbolEnumerable();
                Assert.AreEqual(Symbols.SPY, symbols.Single());
            }
        }

        [Test]
        public void PyObjectNonSymbolObjectConvertToSymbolEnumerable()
        {
            using (Py.GIL())
            {
                Assert.Throws<ArgumentException>(() => new PyInt(1).ConvertToSymbolEnumerable().ToList());
            }
        }

        [Test]
        public void PyObjectDictionaryConvertToDictionary_Success()
        {
            using (Py.GIL())
            {
                var actualDictionary = PyModule.FromString(
                    "PyObjectDictionaryConvertToDictionary_Success",
                    @"
from datetime import datetime as dt
actualDictionary = dict()
actualDictionary.update({'SPY': dt(2019,10,3)})
actualDictionary.update({'QQQ': dt(2019,10,4)})
actualDictionary.update({'IBM': dt(2019,10,5)})
"
                ).GetAttr("actualDictionary").ConvertToDictionary<string, DateTime>();

                Assert.AreEqual(3, actualDictionary.Count);
                var expectedDictionary = new Dictionary<string, DateTime>
                {
                    {"SPY", new DateTime(2019,10,3) },
                    {"QQQ", new DateTime(2019,10,4) },
                    {"IBM", new DateTime(2019,10,5) },
                };

                foreach (var kvp in expectedDictionary)
                {
                    Assert.IsTrue(actualDictionary.ContainsKey(kvp.Key));
                    var actual = actualDictionary[kvp.Key];
                    Assert.AreEqual(kvp.Value, actual);
                }
            }
        }

        [Test]
        public void ManagedDictionaryPyObjectConvertToDictionary_Success()
        {
            var expected = new Dictionary<string, DateTime> { { "SPY", new DateTime(2019, 10, 3) } };
            using (Py.GIL())
            {
                using var pyObject = expected.ToPython();

                Assert.AreSame(expected, pyObject.ConvertToDictionary<string, DateTime>());
                Assert.Throws<ArgumentException>(() => pyObject.ConvertToDictionary<string, int>());
            }
        }

        [Test]
        public void PyObjectDictionaryConvertToDictionary_FailNotDictionary()
        {
            using (Py.GIL())
            {
                var pyObject = PyModule.FromString(
                    "PyObjectDictionaryConvertToDictionary_FailNotDictionary",
                    "actualDictionary = list()"
                ).GetAttr("actualDictionary");

                Assert.Throws<ArgumentException>(() => pyObject.ConvertToDictionary<string, DateTime>());
            }
        }

        [Test]
        public void PyObjectDictionaryConvertToDictionary_FailWrongItemType()
        {
            using (Py.GIL())
            {
                var pyObject = PyModule.FromString(
                    "PyObjectDictionaryConvertToDictionary_FailWrongItemType",
                    @"
actualDictionary = dict()
actualDictionary.update({'SPY': 3})
actualDictionary.update({'QQQ': 4})
actualDictionary.update({'IBM': 5})
"
                ).GetAttr("actualDictionary");

                Assert.Throws<ArgumentException>(() => pyObject.ConvertToDictionary<string, DateTime>());
            }
        }

        public class TestGenericClass<T>
        {
            public T Value { get; set; }
        }

        public static TestGenericClass<int> GetGenericClassObject()
        {
            return new TestGenericClass<int>();
        }

        [Test]
        public void PyObjectConvertFromGenericCSharpType()
        {
            using (Py.GIL())
            {
                var module = PyModule.FromString(
                    "PyObjectConvertFromGenericCSharpType",
                    @"
from QuantConnect.Tests.Common.Util import ExtensionsTests

def GetGenericClassObject():
    return ExtensionsTests.GetGenericClassObject()
");

                var genericObject = module.GetAttr("GetGenericClassObject").Invoke();
                var result = genericObject.TryConvert<TestGenericClass<int>>(out var _);
                Assert.IsTrue(result);
            }
        }

        [Test]
        public void PyObjectConvertPythonTypeDerivedFromCSharpType([Values] bool allowPythonDerivative)
        {
            using (Py.GIL())
            {
                var module = PyModule.FromString(
                    "PyObjectConvertPythonTypeDerivedFromCSharpType",
                    @"
from AlgorithmImports import *

class TestPythonDerivedClass(PythonData):
    pass
");

                var obj = module.GetAttr("TestPythonDerivedClass").Invoke();
                var result = obj.TryConvert<PythonData>(out var _, allowPythonDerivative);

                Assert.AreEqual(allowPythonDerivative, result);
            }
        }

        [Test]
        public void BatchByDoesNotDropItems()
        {
            var list = new List<int> { 1, 2, 3, 4, 5 };
            var by2 = list.BatchBy(2).ToList();
            Assert.AreEqual(3, by2.Count);
            Assert.AreEqual(2, by2[0].Count);
            Assert.AreEqual(2, by2[1].Count);
            Assert.AreEqual(1, by2[2].Count);
            CollectionAssert.AreEqual(list, by2.SelectMany(x => x));
        }

        [Test]
        public void ToOrderTicketCreatesCorrectTicket()
        {
            var orderRequest = new SubmitOrderRequest(OrderType.Limit, SecurityType.Equity, Symbols.USDJPY, 1000, 0, 1.11m, DateTime.Now, "Pepe");
            var order = Order.CreateOrder(orderRequest);
            order.Status = OrderStatus.Submitted;
            order.Id = 11;
            var orderTicket = order.ToOrderTicket(null);
            Assert.AreEqual(order.Id, orderTicket.OrderId);
            Assert.AreEqual(order.Quantity, orderTicket.Quantity);
            Assert.AreEqual(order.Status, orderTicket.Status);
            Assert.AreEqual(order.Type, orderTicket.OrderType);
            Assert.AreEqual(order.Symbol, orderTicket.Symbol);
            Assert.AreEqual(order.Tag, orderTicket.Tag);
            Assert.AreEqual(order.Time, orderTicket.Time);
            Assert.AreEqual(order.SecurityType, orderTicket.SecurityType);
        }

        [TestCase(4000, "4K")]
        [TestCase(4103, "4.1K")]
        [TestCase(40000, "40K")]
        [TestCase(45321, "45.3K")]
        [TestCase(654321, "654K")]
        [TestCase(600031, "600K")]
        [TestCase(1304303, "1.3M")]
        [TestCase(2600000, "2.6M")]
        [TestCase(26000000, "26M")]
        [TestCase(260000000, "260M")]
        [TestCase(2600000000, "2.6B")]
        [TestCase(26000000000, "26B")]
        public void ToFinancialFigures(double number, string expected)
        {
            var value = ((decimal)number).ToFinancialFigures();
            Assert.AreEqual(expected, value);
        }

        [Test]
        public void DecimalTruncateTo3DecimalPlaces()
        {
            var value = 10.999999m;
            Assert.AreEqual(10.999m, value.TruncateTo3DecimalPlaces());
        }

        [Test]
        public void DecimalTruncateTo3DecimalPlacesDoesNotThrowException()
        {
            var value = decimal.MaxValue;
            Assert.DoesNotThrow(() => value.TruncateTo3DecimalPlaces());

            value = decimal.MinValue;
            Assert.DoesNotThrow(() => value.TruncateTo3DecimalPlaces());

            value = decimal.MaxValue - 1;
            Assert.DoesNotThrow(() => value.TruncateTo3DecimalPlaces());

            value = decimal.MinValue + 1;
            Assert.DoesNotThrow(() => value.TruncateTo3DecimalPlaces());
        }

        [Test]
        public void DecimalAllowExponentTests()
        {
            const string strWithExponent = "5e-5";
            Assert.AreEqual(strWithExponent.ToDecimalAllowExponent(), 0.00005);
            Assert.AreNotEqual(strWithExponent.ToDecimal(), 0.00005);
            Assert.AreEqual(strWithExponent.ToDecimal(), 10275);
        }

        [Test]
        public void DateRulesToFunc()
        {
            var mhdb = MarketHoursDatabase.FromDataFolder();
            var dateRules = new DateRules(null, new SecurityManager(
                new TimeKeeper(new DateTime(2015, 1, 1), DateTimeZone.Utc)), DateTimeZone.Utc, mhdb);
            var first = new DateTime(2015, 1, 10);
            var second = new DateTime(2015, 1, 30);
            var dateRule = dateRules.On(first, second);
            var func = dateRule.ToFunc();

            Assert.AreEqual(first, func(new DateTime(2015, 1, 1)));
            Assert.AreEqual(first, func(new DateTime(2015, 1, 5)));
            Assert.AreEqual(second, func(first));
            Assert.AreEqual(Time.EndOfTime, func(second));
            Assert.AreEqual(Time.EndOfTime, func(second));
        }

        [Test]
        [TestCase(OptionRight.Call, true, OrderDirection.Sell)]
        [TestCase(OptionRight.Call, false, OrderDirection.Buy)]
        [TestCase(OptionRight.Put, true, OrderDirection.Buy)]
        [TestCase(OptionRight.Put, false, OrderDirection.Sell)]
        public void GetsExerciseDirection(OptionRight right, bool isShort, OrderDirection expected)
        {
            var actual = right.GetExerciseDirection(isShort);
            Assert.AreEqual(expected, actual);
        }

        [Test]
        public void AppliesScalingToEquityTickQuotes()
        {
            // This test ensures that all Ticks with TickType == TickType.Quote have adjusted BidPrice and AskPrice.
            // Relevant issue: https://github.com/QuantConnect/Lean/issues/4788

            var algo = new QCAlgorithm();
            var dataFeed = new NullDataFeed();

            algo.SubscriptionManager.SetDataManager(new DataManager(
                dataFeed,
                new UniverseSelection(
                    algo,
                    new SecurityService(
                        new CashBook(),
                        MarketHoursDatabase.FromDataFolder(),
                        SymbolPropertiesDatabase.FromDataFolder(),
                        algo,
                        null,
                        null,
                        algorithm: algo),
                    new DataPermissionManager(),
                    TestGlobals.DataProvider
                ),
                algo,
                new TimeKeeper(DateTime.UtcNow),
                MarketHoursDatabase.FromDataFolder(),
                false,
                null,
                new DataPermissionManager()
            ));

            algo.HistoryProvider = new SubscriptionDataReaderHistoryProvider();
            algo.HistoryProvider.Initialize(
                new HistoryProviderInitializeParameters(
                    null,
                    null,
                    null,
                    TestGlobals.DataCacheProvider,
                    TestGlobals.MapFileProvider,
                    TestGlobals.FactorFileProvider,
                    (_) => { },
                    false,
                    new DataPermissionManager(),
                    algo.ObjectStore,
                    algo.Settings));

            algo.SetStartDate(DateTime.UtcNow.AddDays(-1));

            var history = algo.History(new[] { Symbols.IBM }, new DateTime(2013, 10, 7), new DateTime(2013, 10, 8), Resolution.Tick).ToList();
            Assert.AreEqual(57460, history.Count);

            foreach (var slice in history)
            {
                if (!slice.Ticks.ContainsKey(Symbols.IBM))
                {
                    continue;
                }

                foreach (var tick in slice.Ticks[Symbols.IBM])
                {
                    if (tick.BidPrice != 0)
                    {
                        Assert.LessOrEqual(Math.Abs(tick.Value - tick.BidPrice), 0.05);
                    }
                    if (tick.AskPrice != 0)
                    {
                        Assert.LessOrEqual(Math.Abs(tick.Value - tick.AskPrice), 0.05);
                    }
                }
            }
        }

        [Test]
        [TestCase(PositionSide.Long, OrderDirection.Buy)]
        [TestCase(PositionSide.Short, OrderDirection.Sell)]
        [TestCase(PositionSide.None, OrderDirection.Hold)]
        public void ToOrderDirection(PositionSide side, OrderDirection expected)
        {
            Assert.AreEqual(expected, side.ToOrderDirection());
        }

        [Test]
        [TestCase(OrderDirection.Buy, PositionSide.Long, false)]
        [TestCase(OrderDirection.Buy, PositionSide.Short, true)]
        [TestCase(OrderDirection.Buy, PositionSide.None, false)]
        [TestCase(OrderDirection.Sell, PositionSide.Long, true)]
        [TestCase(OrderDirection.Sell, PositionSide.Short, false)]
        [TestCase(OrderDirection.Sell, PositionSide.None, false)]
        [TestCase(OrderDirection.Hold, PositionSide.Long, false)]
        [TestCase(OrderDirection.Hold, PositionSide.Short, false)]
        [TestCase(OrderDirection.Hold, PositionSide.None, false)]
        public void Closes(OrderDirection direction, PositionSide side, bool expected)
        {
            Assert.AreEqual(expected, direction.Closes(side));
        }

        [Test]
        public void ListEquals()
        {
            var left = new[] { 1, 2, 3 };
            var right = new[] { 1, 2, 3 };
            Assert.IsTrue(left.ListEquals(right));

            right[2] = 4;
            Assert.IsFalse(left.ListEquals(right));
        }

        [Test]
        public void GetListHashCode()
        {
            var ints1 = new[] { 1, 2, 3 };
            var ints2 = new[] { 1, 3, 2 };
            var longs = new[] { 1L, 2L, 3L };
            var decimals = new[] { 1m, 2m, 3m };

            // ordering dependent
            Assert.AreNotEqual(ints1.GetListHashCode(), ints2.GetListHashCode());

            Assert.AreEqual(ints1.GetListHashCode(), decimals.GetListHashCode());

            // known type collision - long has same hash code as int within the int range
            // we could take a hash of typeof(T) but this would require ListEquals to enforce exact types
            // and we would prefer to allow typeof(T)'s GetHashCode and Equals to make this determination.
            Assert.AreEqual(ints1.GetListHashCode(), longs.GetListHashCode());

            // deterministic
            Assert.AreEqual(ints1.GetListHashCode(), new[] { 1, 2, 3 }.GetListHashCode());
        }

        [Test]
        [TestCase("0.999", "0.0001", "0.999")]
        [TestCase("0.999", "0.001", "0.999")]
        [TestCase("0.999", "0.01", "1.000")]
        [TestCase("0.999", "0.1", "1.000")]
        [TestCase("0.999", "1", "1.000")]
        [TestCase("0.999", "2", "0")]
        [TestCase("1.0", "0.15", "1.05")]
        [TestCase("1.05", "0.15", "1.05")]
        [TestCase("0.975", "0.15", "1.05")]
        [TestCase("-0.975", "0.15", "-1.05")]
        [TestCase("-1.0", "0.15", "-1.05")]
        [TestCase("-1.05", "0.15", "-1.05")]
        public void DiscretelyRoundBy(string valueString, string quantaString, string expectedString)
        {
            var value = decimal.Parse(valueString, CultureInfo.InvariantCulture);
            var quanta = decimal.Parse(quantaString, CultureInfo.InvariantCulture);
            var expected = decimal.Parse(expectedString, CultureInfo.InvariantCulture);
            var actual = value.DiscretelyRoundBy(quanta);
            Assert.AreEqual(expected, actual);
        }

        [TestCase(new int[] { 1, 2 }, 1)]
        [TestCase(new int[] { -1, 10 }, 1)]
        [TestCase(new int[] { 2, -5 }, 1)]
        [TestCase(new int[] { 1, 2, 3 }, 1)]
        [TestCase(new int[] { 200, -11, 7 }, 1)]
        [TestCase(new int[] { 10, 20 }, 10)]
        [TestCase(new int[] { -10, 100 }, 10)]
        [TestCase(new int[] { 20, -50 }, 10)]
        [TestCase(new int[] { 10, 20, 30 }, 10)]
        [TestCase(new int[] { 1000, -55, 35 }, 5)]
        [TestCase(new int[] { 24, 148, 36, 48, 52, 364 }, 4)]
        [TestCase(new int[] { 41, 43, 47, 53, 59, 61, 67, 71, 73, 79, 83, 89, 97 }, 1)]
        public void GreatestCommonDivisorTests(int[] values, int expectedResult)
        {
            Assert.AreEqual(expectedResult, values.GreatestCommonDivisor());
        }

        [Test]
        public void ConvertsPythonUniverseSelectionSymbolIDDelegateToSymbolDelegate()
        {
            using (Py.GIL())
            {
                var module = PyModule.FromString(
                    "ConvertsPythonUniverseSelectionSymbolIDDelegateToSymbolDelegate",
                    @"
def select_symbol(fundamental):
    return [str(x.Symbol.ID) for x in fundamental]
"
                );
                var selectSymbolPythonMethod = module.GetAttr("select_symbol");
                Assert.IsTrue(selectSymbolPythonMethod.TryAs(out Func<IEnumerable<Fundamental>, object> selectSymbols));
                Assert.IsNotNull(selectSymbols);

                var selectSymbolsUniverseDelegate = selectSymbols.ConvertToUniverseSelectionSymbolDelegate();

                var reference = new DateTime(2024, 2, 1);
                var fundamentals = new List<Fundamental>()
                {
                    new Fundamental(reference, Symbols.SPY),
                    new Fundamental(reference, Symbols.AAPL),
                    new Fundamental(reference, Symbols.IBM),
                    new Fundamental(reference, Symbols.GOOG)
                };

                List<Symbol> symbols = null;
                Assert.DoesNotThrow(() => symbols = selectSymbolsUniverseDelegate(fundamentals).ToList());
                CollectionAssert.IsNotEmpty(symbols);
                Assert.That(symbols, Is.All.Matches<Symbol>(x => fundamentals.Any(fund => fund.Symbol == x)));
            }
        }

        [TestCaseSource(nameof(DivideCases))]
        public void SafeDivisionWorksAsExpectedWithEdgeCases(decimal numerator, decimal denominator)
        {
            Assert.DoesNotThrow(() => numerator.SafeDivision(denominator));
        }

        [TestCase("GOOGL", "2004/08/19", "2024/03/01", 2, "GOOG,GOOGL")] // IPO: August 19, 2004
        [TestCase("GOOGL", "2010/02/01", "2012/03/01", 1, "GOOG")]
        [TestCase("GOOGL", "2014/04/02", "2024/03/01", 2, "GOOG,GOOGL")] // The restructuring: "GOOG" to "GOOGL"
        [TestCase("GOOGL", "2014/02/01", "2024/03/01", 2, "GOOG,GOOGL")]
        [TestCase("GOOGL", "2020/02/01", "2024/03/01", 1, "GOOGL")]
        [TestCase("GOOGL", "2023/02/01", "2024/03/01", 1, "GOOGL")]
        [TestCase("GOOG", "2020/02/01", "2024/03/01", 1, "GOOG")]
        [TestCase("AAPL", "2008/02/01", "2024/03/01", 1, "AAPL")]
        [TestCase("AAPL", "2008/02/01", "2024/03/01", 1, "AAPL")]
        [TestCase("GOOG", "2014/04/03", "2024/03/01", 1, "GOOG")] // The restructuring: April 2, 2014 "GOOCV" to "GOOG"
        [TestCase("GOOG", "2013/04/03", "2014/04/01", 1, "GOOCV")]
        [TestCase("GOOG", "2013/04/03", "2024/03/01", 2, "GOOCV,GOOG")]
        [TestCase("GOOG", "2015/04/03", "2024/03/01", 1, "GOOG")]
        [TestCase("GOOCV", "2010/01/01", "2024/03/01", 2, "GOOCV,GOOG")]
        [TestCase("GOOG", "2014/01/01", "2024/03/01", 2, "GOOCV,GOOG")]
        [TestCase("SPWR", "2005/11/17", "2024/03/01", 3, "SPWR,SPWRA,SPWR")] // IPO: November 17, 2005
        [TestCase("SPWR", "2023/11/16", "2024/03/01", 1, "SPWR")]
        [TestCase("NFLX", "2023/11/16", "2024/03/01", 0, null, Description = "The Symbol is not mapped")]
        public void GetHistoricalSymbolNamesByDateRequest(string ticker, DateTime startDateTime, DateTime endDateTime, int expectedAmount, string expectedTickers)
        {
            var symbol = Symbol.Create(ticker, SecurityType.Equity, Market.USA);

            var request = TestsHelpers.GetHistoryRequest(symbol, startDateTime, endDateTime, Resolution.Daily, TickType.Trade);

            var tickers = TestGlobals.MapFileProvider.RetrieveSymbolHistoricalDefinitionsInDateRange(symbol, request.StartTimeUtc, request.EndTimeUtc).ToList();

            Assert.That(tickers.Count, Is.EqualTo(expectedAmount));

            if (tickers.Count != 0)
            {
                Assert.That(tickers.First().StartDateTimeLocal, Is.EqualTo(startDateTime));
                Assert.That(tickers.Last().EndDateTimeLocal, Is.EqualTo(endDateTime));

                if (expectedTickers != null)
                {
                    foreach (var (actualTicker, expectedTicker) in tickers.Zip(expectedTickers.Split(','), (t, et) => (t.Ticker, et)))
                    {
                        Assert.That(actualTicker, Is.EqualTo(expectedTicker));
                    }
                }
            }
        }

        [TestCase(Futures.Indices.SP500EMini, "2023/11/16", 1)]
        [TestCase(Futures.Metals.Gold, "2023/11/16", 0, Description = "The startDateTime is not mapped")]
        public void GetHistoricalFutureSymbolNamesByDateRequest(string ticker, DateTime expiryTickerDate, int expectedAmount)
        {
            var futureSymbol = Symbols.CreateFutureSymbol(ticker, expiryTickerDate);

            var tickers =
                TestGlobals.MapFileProvider.RetrieveSymbolHistoricalDefinitionsInDateRange(futureSymbol, new DateTime(2023, 11, 5), expiryTickerDate).ToList();

            Assert.That(tickers.Count, Is.EqualTo(expectedAmount));
        }

        [TestCaseSource(nameof(GetPythonPropertyOfACustomIndicatorWorksTestCases))]
        public void GetPythonPropertyOfACustomIndicatorWorks(string stringModule, string propertyName, bool implementsProperty, bool expectedPropertyValue)
        {
            using (Py.GIL())
            {
                var module = PyModule.FromString(Guid.NewGuid().ToString(), stringModule);
                var indicator = module.GetAttr("CustomSimpleMovingAverage")
                .Invoke("custom".ToPython(), 10.ToPython());

                Assert.AreEqual(implementsProperty, indicator.GetPythonBoolPropertyWithChecks(propertyName) != null);
                if (implementsProperty)
                {
                    var property = indicator.GetPythonBoolPropertyWithChecks(propertyName);
                    var value = BasePythonWrapper<IIndicator>.PythonRuntimeChecker.ConvertAndDispose<bool>(property, propertyName, isMethod: false);
                    Assert.AreEqual(expectedPropertyValue, value);
                }
            }
        }

        [Test]
        public void TryGetFromCsv_EmptyCsv_ReturnsNull()
        {
            var csvLine = "";
            var index = 0;

            Assert.IsFalse(csvLine.TryGetFromCsv(index, out var result));
            Assert.IsTrue(result.IsEmpty);
        }

        [Test]
        public void TryGetFromCsv_SingleValue_ReturnsValue()
        {
            var csvLine = "value";
            var index = 0;

            Assert.IsTrue(csvLine.TryGetFromCsv(index, out var result));
            Assert.AreEqual("value", result.ToString());
        }

        [TestCase("value1,value2,value3", 0, "value1")]
        [TestCase("value1,value2,value3", 1, "value2")]
        [TestCase("value1,value2,value3", 2, "value3")]
        [TestCase("value1,value2,value3,", 0, "value1")]
        [TestCase("value1,value2,value3,", 1, "value2")]
        [TestCase("value1,value2,value3,", 2, "value3")]
        [TestCase("value1,value2,value3,", 3, "")]
        public void TryGetFromCsv_MultipleValues_ReturnsCorrectValue(string csvLine, int index, string expectedValue)
        {
            Assert.IsTrue(csvLine.TryGetFromCsv(index, out var result));
            Assert.AreEqual(expectedValue, result.ToString());
        }

        [TestCase(-1)]
        [TestCase(3)]
        public void TryGetFromCsv_InvalidIndex_ReturnsNull(int index)
        {
            var csvLine = "value1,value2,value3";
            Assert.IsFalse(csvLine.TryGetFromCsv(index, out var result));
            Assert.IsTrue(result.IsEmpty);
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(3)]
        public void TryGetDecimalFromCsv_InvalidTypeOrIndex_ReturnsZero(int index)
        {
            var csvLine = "value1,value2,value3";
            Assert.IsFalse(csvLine.TryGetDecimalFromCsv(index, out var result));
            Assert.AreEqual(0, result);
        }

        [TestCase(0, 2.0)]
        [TestCase(1, 1.234)]
        public void TryGetDecimalFromCsv_ReturnsDecimalValue(int index, decimal expectedValue)
        {
            var csvLine = "2,1.234";
            Assert.IsTrue(csvLine.TryGetDecimalFromCsv(index, out var result));
            Assert.AreEqual(expectedValue, result);
        }

        [Test]
        public void GetsEnumStringInPython([Values] bool useIntValue)
        {
            using (Py.GIL())
            {
                var module = PyModule.FromString(
                    "GetsEnumStringInPython",
                    @"
from AlgorithmImports import *

def get_enum_string(value):
    return Extensions.get_enum_string(value, Resolution)
"
                );

                using var getEnumString = module.GetAttr("get_enum_string");
                var enumValue = Resolution.Minute;
                using var pyEnumValue = useIntValue ? Convert.ToInt64(enumValue).ToPython() : enumValue.ToPython();
                var enumString = getEnumString.Invoke(pyEnumValue).As<string>();

                Assert.AreEqual(nameof(Resolution.Minute), enumString);
            }
        }

        private class TestDto
        {
            public string Name { get; set; }
            public DateTime Date { get; set; }
            public decimal Amount { get; set; }
        }

        [Test]
        public void JsonStreamSerializationRoundTrip()
        {
            var original = new TestDto()
            {
                Name = "Test",
                Date = new DateTime(2024, 1, 1),
                Amount = 123.45m
            };

            using var stream = new MemoryStream();
            original.SerializeJsonToStream(stream);

            stream.Seek(0, SeekOrigin.Begin);
            var deserialized = stream.DeserializeJson<TestDto>();

            Assert.AreEqual(original.Name, deserialized.Name);
            Assert.AreEqual(original.Date, deserialized.Date);
            Assert.AreEqual(original.Amount, deserialized.Amount);
        }

        [Test]
        public void JsonStringSerializationRoundTrip()
        {
            var original = new TestDto()
            {
                Name = "Test",
                Date = new DateTime(2024, 1, 1),
                Amount = 123.45m
            };

            var jsonString = original.SerializeJsonToString();
            var deserialized = jsonString.DeserializeJson<TestDto>();

            Assert.AreEqual(original.Name, deserialized.Name);
            Assert.AreEqual(original.Date, deserialized.Date);
            Assert.AreEqual(original.Amount, deserialized.Amount);
        }

        [Test]
        public void TryDownloadDataDeserializesToCorrectType()
        {
            var json = "{\"Open\": 10.5, \"High\": 12.0, \"Low\": 9.5, \"Close\": 11.0}";
            using var client = MockClient(json, HttpStatusCode.OK);

            bool success = client.TryDownloadData<Bar>("http://test.com", out var bar, out _);

            Assert.IsTrue(success);
            Assert.AreEqual(10.5m, bar.Open);
            Assert.AreEqual(12.0m, bar.High);
            Assert.AreEqual(9.5m, bar.Low);
            Assert.AreEqual(11.0m, bar.Close);
        }

        [TestCase("{\"Sucess\": true}")]
        [TestCase("Plain text response")]
        public void TryDownloadDataReturnsRawResponseWhenTypeIsString(string json)
        {
            using var client = MockClient(json, HttpStatusCode.OK);

            bool success1 = client.TryDownloadData<string>("http://test.com", out var result1, out _);
            bool success2 = client.TryDownloadData("http://test.com", out var result2, out _);

            Assert.IsTrue(success1 && success2);
            Assert.AreEqual(json, result1);
            Assert.AreEqual(json, result2);
        }

        [Test]
        public void TryDownloadDataHandlesNetworkError()
        {
            var handlerMock = new Mock<HttpMessageHandler>();
            handlerMock
               .Protected()
               .Setup<Task<HttpResponseMessage>>(
                  "SendAsync",
                  ItExpr.IsAny<HttpRequestMessage>(),
                  ItExpr.IsAny<CancellationToken>())
               .ThrowsAsync(new HttpRequestException("Network connection failed!"));

            using var client = new HttpClient(handlerMock.Object);

            bool success = client.TryDownloadData<Bar>("http://test.com", out var result, out var statusCode);

            Assert.IsFalse(success);
            Assert.IsNull(result);
            Assert.IsNull(statusCode);
        }

        private static HttpClient MockClient(string content, HttpStatusCode code)
        {
            var handlerMock = new Mock<HttpMessageHandler>();

            handlerMock
               .Protected()
               .Setup<Task<HttpResponseMessage>>(
                  "SendAsync",
                  ItExpr.IsAny<HttpRequestMessage>(),
                  ItExpr.IsAny<CancellationToken>())
               .Returns(() => Task.FromResult(new HttpResponseMessage
               {
                   StatusCode = code,
                   Content = new StringContent(content),
               }));

            return new HttpClient(handlerMock.Object);
        }

        private static TestCaseData[] MirrorOptionTestCases
        {
            get
            {
                var spy = Symbol.Create("SPY", SecurityType.Equity, Market.USA);
                var spx = Symbol.Create("SPX", SecurityType.Index, Market.USA);

                var strike = 100m;
                var expiry = new DateTime(2021, 1, 1);

                var spyCall = Symbol.CreateOption(spy, Market.USA, OptionStyle.American, OptionRight.Call, strike, expiry);
                var spyPut = Symbol.CreateOption(spy, Market.USA, OptionStyle.American, OptionRight.Put, strike, expiry);

                var spxCall = Symbol.CreateOption(spx, Market.USA, OptionStyle.European, OptionRight.Call, strike, expiry);
                var spxPut = Symbol.CreateOption(spx, Market.USA, OptionStyle.European, OptionRight.Put, strike, expiry);

                var spxwCall = Symbol.CreateOption(spx, "SPXW", Market.USA, OptionStyle.European, OptionRight.Call, strike, expiry);
                var spxwPut = Symbol.CreateOption(spx, "SPXW", Market.USA, OptionStyle.European, OptionRight.Put, strike, expiry);

                return new[]
                {
                    new TestCaseData(spyCall).Returns(spyPut),
                    new TestCaseData(spyPut).Returns(spyCall),

                    new TestCaseData(spxCall).Returns(spxPut),
                    new TestCaseData(spxPut).Returns(spxCall),

                    new TestCaseData(spxwCall).Returns(spxwPut),
                    new TestCaseData(spxwPut).Returns(spxwCall),
                };
            }
        }

        [TestCaseSource(nameof(MirrorOptionTestCases))]
        public Symbol GetsCorrectMirrorOption(Symbol optionSymbol)
        {
            return optionSymbol.GetMirrorOptionSymbol();
        }

        private PyObject ConvertToPyObject(object value)
        {
            using (Py.GIL())
            {
                return value.ToPython();
            }
        }

        private class Super<T>
        {
        }

        private class Derived1 : Super<int>
        {
        }

        private class Derived2 : Derived1
        {
        }

        private static Security CreateSecurity(Symbol symbol)
        {
            var entry = MarketHoursDatabase.FromDataFolder()
                .GetEntry(symbol.ID.Market, symbol, symbol.SecurityType);

            return new Security(symbol,
                entry.ExchangeHours,
                new Cash(Currencies.USD, 0, 1),
                SymbolProperties.GetDefault(Currencies.USD),
                ErrorCurrencyConverter.Instance,
                RegisteredSecurityDataTypesProvider.Null,
                new SecurityCache()
            );
        }

        private static object[] DivideCases =
        {
            new decimal[] { 100000000000000000000m, 0.000000000001m },
            new decimal[] { -100000000000000000000m, 0.000000000001m },
            new decimal[] { 1, 0 },
            new decimal[] { 0.0000000000000001m, 10000000000000000000000000000m },
            new decimal[] { -0.000000000000001m, 10000000000000000000000000000m },
        };

        private static object[] GetPythonPropertyOfACustomIndicatorWorksTestCases =
        {
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    def custom_property(self):
        return True

    # Update method is mandatory
    def update(self, input):
        return True
", "custom_property", false, true},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    def custom_property(self):
        return False

    # Update method is mandatory
    def update(self, input):
        return True
", "custom_property", false, false},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    # Update method is mandatory
    def update(self, input):
        return True
", "custom_property",false, false},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    @property
    def custom_property(self):
        return True

    # Update method is mandatory
    def update(self, input):
        return True
", "custom_property", true, true},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    @property
    def custom_property(self):
        return False

    # Update method is mandatory
    def update(self, input):
        return True
", "custom_property", true, false},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)
        self.custom_property = False

    @property
    def custom_property(self):
        return self._custom_property

    @custom_property.setter
    def custom_property(self, value):
        self._custom_property = value

    # Update method is mandatory
    def update(self, input):
        return True
", "custom_property", true, false},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)
        self.custom_property = True

    @property
    def custom_property(self):
        return self._custom_property

    @custom_property.setter
    def custom_property(self, value):
        self._custom_property = value

    # Update method is mandatory
    def update(self, input):
        return True
", "custom_property", true, true},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)
        self.is_ready = True

    @property
    def is_ready(self):
        return self._is_ready

    @is_ready.setter
    def is_ready(self, value):
        self._is_ready = value

    # Update method is mandatory
    def update(self, input):
        return True
", "is_ready", true, true},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)
        self.is_ready = False

    @property
    def is_ready(self):
        return self._is_ready

    @is_ready.setter
    def is_ready(self, value):
        self._is_ready = value

    # Update method is mandatory
    def update(self, input):
        return True
", "is_ready", true, false},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    @property
    def is_ready(self):
        return False

    # Update method is mandatory
    def update(self, input):
        return True
", "is_ready", true, false},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    @property
    def is_ready(self):
        return True

    # Update method is mandatory
    def update(self, input):
        return True
", "is_ready", true, true},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    def is_ready(self):
        return False

    # Update method is mandatory
    def update(self, input):
        return True
", "is_ready", false, false},
            new object[] { $@"
from AlgorithmImports import *
from collections import deque

class CustomSimpleMovingAverage(PythonIndicator):
    def __init__(self, name, period):
        self.name = name
        self.value = 0
        self.period = period
        self.warm_up_period = period
        self.queue = deque(maxlen=period)

    # Update method is mandatory
    def update(self, input):
        return True
", "is_ready", false, false},
        };
    }
}
