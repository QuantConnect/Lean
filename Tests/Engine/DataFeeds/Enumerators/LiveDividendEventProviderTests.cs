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
using System.Linq;
using NUnit.Framework;
using QuantConnect.Data;
using QuantConnect.Securities;
using QuantConnect.Interfaces;
using QuantConnect.Data.Market;
using System.Collections.Generic;
using QuantConnect.Data.Auxiliary;
using QuantConnect.Data.UniverseSelection;
using QuantConnect.Tests.Common.Data.UniverseSelection;
using QuantConnect.Lean.Engine.DataFeeds;
using QuantConnect.Lean.Engine.DataFeeds.Enumerators;

namespace QuantConnect.Tests.Engine.DataFeeds.Enumerators
{
    [TestFixture]
    public class LiveDividendEventProviderTests
    {
        // the dividend's row is keyed to Monday 2026-11-30, the trading day before its Tuesday ex-date
        private static readonly DateTime RowDate = new(2026, 11, 30);
        private static readonly CorporateFactorRow DividendRow = new(RowDate, 0.9967591m, 1, 91.67m);
        private static readonly CorporateFactorRow LastRow = new(new DateTime(2050, 12, 31), 1, 1, 0);

        private TestFactorFileProvider _factorFileProvider;
        private LiveDividendEventProvider _provider;
        private SubscriptionDataConfig _config;

        [SetUp]
        public void SetUp()
        {
            _config = new SubscriptionDataConfig(typeof(TradeBar), Symbols.AAPL, Resolution.Minute, TimeZones.NewYork, TimeZones.NewYork,
                false, false, false);
            _factorFileProvider = new TestFactorFileProvider();
            _provider = new LiveDividendEventProvider();
        }

        [TestCase("20261130", "20261201")]
        [TestCase("20261130", "20261202")]
        [TestCase("20261127", "20261201")]
        [TestCase("20261127", "20261204")]
        public void EmitsDividendWhoseRowArrivesAfterItsDate(string start, string rowArrival)
        {
            var startDate = Parse.DateTimeExact(start, DateFormat.EightCharacter);
            var arrivalDate = Parse.DateTimeExact(rowArrival, DateFormat.EightCharacter);
            SetFactorFile(withDividend: false);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= arrivalDate.AddDays(3); date = date.AddDays(1))
            {
                if (date == arrivalDate)
                {
                    SetFactorFile(withDividend: true);
                }
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            Assert.AreEqual(1, dividends.Count);
            Assert.AreEqual(arrivalDate, dividends[0].Date);
            Assert.AreEqual(arrivalDate, dividends[0].Dividend.Time);
            Assert.AreEqual(0.30m, dividends[0].Dividend.Distribution);
            Assert.AreEqual(91.67m, dividends[0].Dividend.ReferencePrice);
            Assert.AreEqual(0.30m, _config.SumOfDividends);
        }

        [Test]
        public void EmitsDividendWhoseRowIsAvailableOnItsDateOnce()
        {
            var startDate = new DateTime(2026, 11, 27);
            SetFactorFile(withDividend: true);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= new DateTime(2026, 12, 5); date = date.AddDays(1))
            {
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            Assert.AreEqual(1, dividends.Count);
            Assert.AreEqual(new DateTime(2026, 12, 1), dividends[0].Date);
            Assert.AreEqual(0.30m, dividends[0].Dividend.Distribution);
        }

        [Test]
        public void DoesNotEmitDividendWhoseRowIsBeforeTheFirstTradableDate()
        {
            // the algorithm (re)starts after the row's date with the row already in the factor file
            var startDate = new DateTime(2026, 12, 1);
            SetFactorFile(withDividend: true);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            for (var date = startDate; date <= new DateTime(2026, 12, 5); date = date.AddDays(1))
            {
                CollectionAssert.IsEmpty(GetDividends(date));
            }
        }

        [Test]
        public void EmitsLateDividendTheDateAfterTheDividendOfThePreviousDate()
        {
            var startDate = new DateTime(2026, 11, 27);
            var nextRowDate = new DateTime(2026, 12, 1);
            SetFactorFile(new CorporateFactorRow(nextRowDate, 0.99m, 1, 50m), LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            for (var date = startDate; date <= nextRowDate; date = date.AddDays(1))
            {
                CollectionAssert.IsEmpty(GetDividends(date));
            }

            // the Monday row arrives the morning the Tuesday row's dividend is emitted
            SetFactorFile(new CorporateFactorRow(RowDate, 0.99m * 0.9967591m, 1, 91.67m), new CorporateFactorRow(nextRowDate, 0.99m, 1, 50m), LastRow);

            // a slice holds a single dividend per symbol, so the late one waits for the next date
            CollectionAssert.AreEqual(new[] { 0.50m }, GetDividends(new DateTime(2026, 12, 2)).Select(dividend => dividend.Distribution));
            CollectionAssert.AreEqual(new[] { 0.30m }, GetDividends(new DateTime(2026, 12, 3)).Select(dividend => dividend.Distribution));
            CollectionAssert.IsEmpty(GetDividends(new DateTime(2026, 12, 4)));
            Assert.AreEqual(0.80m, _config.SumOfDividends);
        }

        [Test]
        public void EmitsLateDividendsOfTheSameDateOnSeparateDates()
        {
            var startDate = new DateTime(2026, 11, 27);
            SetFactorFile(LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);
            CollectionAssert.IsEmpty(GetDividends(startDate));
            CollectionAssert.IsEmpty(GetDividends(new DateTime(2026, 11, 30)));

            // the Friday and Monday rows arrive together
            SetFactorFile(new CorporateFactorRow(new DateTime(2026, 11, 27), 0.99m * 0.9967591m, 1, 50m), new CorporateFactorRow(RowDate, 0.9967591m, 1, 91.67m), LastRow);

            CollectionAssert.AreEqual(new[] { 0.50m }, GetDividends(new DateTime(2026, 12, 1)).Select(dividend => dividend.Distribution));
            CollectionAssert.AreEqual(new[] { 0.30m }, GetDividends(new DateTime(2026, 12, 2)).Select(dividend => dividend.Distribution));
            CollectionAssert.IsEmpty(GetDividends(new DateTime(2026, 12, 3)));
            Assert.AreEqual(0.80m, _config.SumOfDividends);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DoesNotEmitAgainDividendWhoseRowMovesToAPastDate(bool rowOnTime)
        {
            var startDate = new DateTime(2026, 11, 27);
            SetFactorFile(rowOnTime ? new[] { DividendRow, LastRow } : new[] { LastRow });
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= new DateTime(2026, 12, 10); date = date.AddDays(1))
            {
                if (date == new DateTime(2026, 12, 2))
                {
                    SetFactorFile(DividendRow, LastRow);
                }
                else if (date == new DateTime(2026, 12, 3))
                {
                    // a revision moves the same distribution to the next row date, which has already been checked
                    SetFactorFile(new CorporateFactorRow(new DateTime(2026, 12, 1), 0.9967591m, 1, 91.67m), LastRow);
                }
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            Assert.AreEqual(1, dividends.Count);
            Assert.AreEqual(new DateTime(2026, 12, rowOnTime ? 1 : 2), dividends[0].Date);
            Assert.AreEqual(0.30m, _config.SumOfDividends);
        }

        [Test]
        public void DoesNotEmitAgainLateDividendRepeatedOnTheTradableDate()
        {
            var startDate = new DateTime(2026, 11, 27);
            var repeatedRowDate = new DateTime(2026, 12, 2);
            SetFactorFile(LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= new DateTime(2026, 12, 10); date = date.AddDays(1))
            {
                if (date == repeatedRowDate)
                {
                    // the late row arrives together with a repeat of it on the tradable date's row
                    SetFactorFile(new CorporateFactorRow(RowDate, 0.9967591m * 0.9967591m, 1, 91.67m),
                        new CorporateFactorRow(repeatedRowDate, 0.9967591m, 1, 91.67m), LastRow);
                }
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            Assert.AreEqual(1, dividends.Count);
            Assert.AreEqual(new DateTime(2026, 12, 3), dividends[0].Date);
            Assert.AreEqual(0.30m, _config.SumOfDividends);
        }

        [Test]
        public void DoesNotEmitAgainLateDividendWhoseRowMovesForward()
        {
            var startDate = new DateTime(2026, 11, 27);
            SetFactorFile(LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= new DateTime(2026, 12, 10); date = date.AddDays(1))
            {
                if (date == new DateTime(2026, 12, 2))
                {
                    SetFactorFile(DividendRow, LastRow);
                }
                else if (date == new DateTime(2026, 12, 4))
                {
                    // a revision moves the row of the dividend emitted late to the tradable date
                    SetFactorFile(new CorporateFactorRow(date, 0.9967591m, 1, 91.67m), LastRow);
                }
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            Assert.AreEqual(1, dividends.Count);
            Assert.AreEqual(new DateTime(2026, 12, 2), dividends[0].Date);
            Assert.AreEqual(0.30m, _config.SumOfDividends);
        }

        [Test]
        public void EmitsWeeklyDividendOfTheSameDistributionAsALateOne()
        {
            var startDate = new DateTime(2026, 11, 27);
            var nextWeekRowDate = new DateTime(2026, 12, 7);
            SetFactorFile(LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= new DateTime(2026, 12, 10); date = date.AddDays(1))
            {
                if (date == new DateTime(2026, 12, 2))
                {
                    SetFactorFile(new CorporateFactorRow(RowDate, 0.9967591m * 0.9967591m, 1, 91.67m),
                        new CorporateFactorRow(nextWeekRowDate, 0.9967591m, 1, 91.67m), LastRow);
                }
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            CollectionAssert.AreEqual(new[] { new DateTime(2026, 12, 2), new DateTime(2026, 12, 8) }, dividends.Select(dividend => dividend.Date));
            CollectionAssert.AreEqual(new[] { 0.30m, 0.30m }, dividends.Select(dividend => dividend.Dividend.Distribution));
            Assert.AreEqual(0.60m, _config.SumOfDividends);
        }

        [Test]
        public void EmitsDividendOfTheSameDistributionAsALateOneLessThanAWeekAfterIt()
        {
            // weekly dividends keyed six days apart around a holiday, the first row arrives late
            var startDate = new DateTime(2026, 11, 20);
            var firstRowDate = new DateTime(2026, 11, 24);
            SetFactorFile(new CorporateFactorRow(RowDate, 0.9967591m, 1, 91.67m), LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= new DateTime(2026, 12, 10); date = date.AddDays(1))
            {
                if (date == new DateTime(2026, 11, 26))
                {
                    SetFactorFile(new CorporateFactorRow(firstRowDate, 0.9967591m * 0.9967591m, 1, 91.67m),
                        new CorporateFactorRow(RowDate, 0.9967591m, 1, 91.67m), LastRow);
                }
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            CollectionAssert.AreEqual(new[] { new DateTime(2026, 11, 26), new DateTime(2026, 12, 1) }, dividends.Select(dividend => dividend.Date));
            Assert.AreEqual(0.60m, _config.SumOfDividends);
        }

        [Test]
        public void DoesNotEmitAgainLateDividendWhoseRowMovesForwardAWeek()
        {
            var startDate = new DateTime(2026, 11, 27);
            var movedRowDate = new DateTime(2026, 12, 7);
            SetFactorFile(LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= new DateTime(2026, 12, 12); date = date.AddDays(1))
            {
                if (date == new DateTime(2026, 12, 2))
                {
                    SetFactorFile(DividendRow, LastRow);
                }
                else if (date == new DateTime(2026, 12, 5))
                {
                    // a revision moves the row of the dividend emitted late a week forward
                    SetFactorFile(new CorporateFactorRow(movedRowDate, 0.9967591m, 1, 91.67m), LastRow);
                }
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            Assert.AreEqual(1, dividends.Count);
            Assert.AreEqual(new DateTime(2026, 12, 2), dividends[0].Date);
            Assert.AreEqual(0.30m, _config.SumOfDividends);
        }

        [Test]
        public void EmitsWeekOldLateDividendAfterTheDividendOfThePreviousDate()
        {
            var startDate = new DateTime(2026, 11, 20);
            var lateRowDate = new DateTime(2026, 11, 25);
            var nextRowDate = new DateTime(2026, 12, 1);
            SetFactorFile(new CorporateFactorRow(nextRowDate, 0.99m, 1, 50m), LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            for (var date = startDate; date <= nextRowDate; date = date.AddDays(1))
            {
                CollectionAssert.IsEmpty(GetDividends(date));
            }

            // the row arrives seven days late, the morning the next row's dividend is emitted
            SetFactorFile(new CorporateFactorRow(lateRowDate, 0.99m * 0.9967591m, 1, 91.67m), new CorporateFactorRow(nextRowDate, 0.99m, 1, 50m), LastRow);

            CollectionAssert.AreEqual(new[] { 0.50m }, GetDividends(new DateTime(2026, 12, 2)).Select(dividend => dividend.Distribution));
            CollectionAssert.AreEqual(new[] { 0.30m }, GetDividends(new DateTime(2026, 12, 3)).Select(dividend => dividend.Distribution));
            CollectionAssert.IsEmpty(GetDividends(new DateTime(2026, 12, 4)));
            Assert.AreEqual(0.80m, _config.SumOfDividends);
        }

        [Test]
        public void EmitsDividendWhoseRowBeforeTheFirstTradableDateArrivesAfterIt()
        {
            // the algorithm starts on Saturday, the Friday row for the Monday ex-date arrives on Monday
            var startDate = new DateTime(2026, 11, 28);
            var fridayRowDate = new DateTime(2026, 11, 27);
            SetFactorFile(LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);

            var dividends = new List<(DateTime Date, Dividend Dividend)>();
            for (var date = startDate; date <= new DateTime(2026, 12, 5); date = date.AddDays(1))
            {
                if (date == RowDate)
                {
                    SetFactorFile(new CorporateFactorRow(fridayRowDate, 0.9967591m, 1, 91.67m), LastRow);
                }
                dividends.AddRange(GetDividends(date).Select(dividend => (date, dividend)));
            }

            Assert.AreEqual(1, dividends.Count);
            Assert.AreEqual(RowDate, dividends[0].Date);
            Assert.AreEqual(0.30m, _config.SumOfDividends);
        }

        [Test]
        public void DoesNotEmitDividendWhoseRowArrivesMoreThanAWeekAfterItsDate()
        {
            SetFactorFile(LastRow);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, RowDate);

            for (var date = RowDate; date <= new DateTime(2026, 12, 12); date = date.AddDays(1))
            {
                if (date == new DateTime(2026, 12, 8))
                {
                    SetFactorFile(DividendRow, LastRow);
                }
                CollectionAssert.IsEmpty(GetDividends(date));
            }
        }

        [Test]
        public void SkipsLateDividendWithoutReferencePrice()
        {
            var startDate = new DateTime(2026, 11, 30);
            SetFactorFile(withDividend: false);
            _provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, startDate);
            CollectionAssert.IsEmpty(GetDividends(startDate));

            SetFactorFile(new CorporateFactorRow(RowDate, 0.9967591m, 1, 0m), LastRow);

            for (var date = startDate.AddDays(1); date <= new DateTime(2026, 12, 5); date = date.AddDays(1))
            {
                CollectionAssert.IsEmpty(GetDividends(date));
            }
        }

        [Test]
        public void BacktestProviderDoesNotEmitDividendWhoseRowIsBeforeTheTradableDate()
        {
            var provider = new DividendEventProvider();
            SetFactorFile(withDividend: true);
            provider.Initialize(_config, _factorFileProvider, TestGlobals.MapFileProvider, new DateTime(2026, 12, 1));

            for (var date = new DateTime(2026, 12, 1); date <= new DateTime(2026, 12, 5); date = date.AddDays(1))
            {
                CollectionAssert.IsEmpty(provider.GetEvents(new NewTradableDateEventArgs(date, null, Symbols.AAPL, null)));
            }
        }

        [Test]
        public void LiveAuxiliaryDataEnumeratorEmitsDividendWhoseRowArrivesAfterItsDate()
        {
            SetFactorFile(withDividend: false);
            var timeProvider = new ManualTimeProvider(new DateTime(2026, 11, 30, 10, 0, 0), TimeZones.NewYork);
            Assert.IsTrue(LiveAuxiliaryDataEnumerator.TryCreate(_config, timeProvider, new SecurityCache(), TestGlobals.MapFileProvider,
                _factorFileProvider, new DateTime(2026, 11, 30), out var enumerator));

            var dividends = new List<(DateTime Time, Dividend Dividend)>();
            // the factor file with the row is refreshed before the Wednesday 8 AM date change, after its Tuesday ex-date
            for (var time = new DateTime(2026, 11, 30, 10, 0, 0); time <= new DateTime(2026, 12, 4, 10, 0, 0); time = time.AddHours(1))
            {
                timeProvider.SetCurrentTime(time);
                if (time == new DateTime(2026, 12, 2, 7, 0, 0))
                {
                    SetFactorFile(withDividend: true);
                }
                Assert.IsTrue(enumerator.MoveNext());
                if (enumerator.Current is Dividend dividend)
                {
                    dividends.Add((time, dividend));
                }
            }
            enumerator.Dispose();

            Assert.AreEqual(1, dividends.Count);
            Assert.AreEqual(new DateTime(2026, 12, 2, 8, 0, 0), dividends[0].Time);
            Assert.AreEqual(0.30m, dividends[0].Dividend.Distribution);
        }

        [Test]
        public void EveryDividendReachesTheSlice()
        {
            var nextRowDate = new DateTime(2026, 12, 1);
            SetFactorFile(new CorporateFactorRow(nextRowDate, 0.99m, 1, 50m), LastRow);
            var timeProvider = new ManualTimeProvider(new DateTime(2026, 11, 27, 10, 0, 0), TimeZones.NewYork);
            Assert.IsTrue(LiveAuxiliaryDataEnumerator.TryCreate(_config, timeProvider, new SecurityCache(), TestGlobals.MapFileProvider,
                _factorFileProvider, new DateTime(2026, 11, 27), out var enumerator));

            var dividends = new List<Dividend>();
            for (var time = new DateTime(2026, 11, 27, 10, 0, 0); time <= new DateTime(2026, 12, 4, 10, 0, 0); time = time.AddHours(1))
            {
                timeProvider.SetCurrentTime(time);
                // the Monday row arrives the morning the Tuesday row's dividend is emitted
                if (time == new DateTime(2026, 12, 2, 7, 0, 0))
                {
                    SetFactorFile(new CorporateFactorRow(RowDate, 0.99m * 0.9967591m, 1, 91.67m), new CorporateFactorRow(nextRowDate, 0.99m, 1, 50m), LastRow);
                }
                Assert.IsTrue(enumerator.MoveNext());
                if (enumerator.Current is Dividend dividend)
                {
                    dividends.Add(dividend);
                }
            }
            enumerator.Dispose();

            var security = new Security(SecurityExchangeHours.AlwaysOpen(TimeZones.NewYork), _config, new Cash(Currencies.USD, 0, 1m),
                SymbolProperties.GetDefault(Currencies.USD), ErrorCurrencyConverter.Instance, RegisteredSecurityDataTypesProvider.Null,
                new SecurityCache());
            var timeSliceFactory = new TimeSliceFactory(TimeZones.NewYork);
            // the data the synchronizer puts in one time slice, it shares a time
            var sliceDividends = dividends.GroupBy(dividend => dividend.EndTime)
                .Select(group => timeSliceFactory.Create(group.Key.ConvertToUtc(TimeZones.NewYork),
                    new List<DataFeedPacket> { new(security, _config, group.ToList<BaseData>()) },
                    SecurityChangesTests.CreateNonInternal(Enumerable.Empty<Security>(), Enumerable.Empty<Security>()),
                    new Dictionary<Universe, BaseDataCollection>()))
                .SelectMany(timeSlice => timeSlice.Slice.Dividends.Values)
                .ToList();

            CollectionAssert.AreEqual(new[] { 0.50m, 0.30m }, sliceDividends.Select(dividend => dividend.Distribution));
            CollectionAssert.AreEqual(new[] { new DateTime(2026, 12, 2), new DateTime(2026, 12, 3) },
                sliceDividends.Select(dividend => dividend.EndTime));
            Assert.AreEqual(0.80m, _config.SumOfDividends);
        }

        private List<Dividend> GetDividends(DateTime date)
        {
            return _provider.GetEvents(new NewTradableDateEventArgs(date, null, Symbols.AAPL, null)).Cast<Dividend>().ToList();
        }

        private void SetFactorFile(bool withDividend)
        {
            SetFactorFile(withDividend ? new[] { DividendRow, LastRow } : new[] { LastRow });
        }

        private void SetFactorFile(params CorporateFactorRow[] rows)
        {
            _factorFileProvider.FactorFile = new CorporateFactorProvider("AAPL", rows);
        }

        private class TestFactorFileProvider : IFactorFileProvider
        {
            public CorporateFactorProvider FactorFile { get; set; }

            public void Initialize(IMapFileProvider mapFileProvider, IDataProvider dataProvider)
            {
            }

            public IFactorProvider Get(Symbol symbol)
            {
                return FactorFile;
            }
        }
    }
}
